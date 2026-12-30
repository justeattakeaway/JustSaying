using Amazon.SQS;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Amazon.SQS.Model;
using JustSaying.AwsTools.MessageHandling;
using JustSaying.Extensions;
using JustSaying.Messaging.Channels.Context;
using JustSaying.Messaging.Monitoring;
using Microsoft.Extensions.Logging;

namespace JustSaying.Messaging.Channels.Flow;

/// <summary>
/// A queue in a subscription group, as the group's <see cref="SubscriptionGroupFlow"/> sees it.
/// </summary>
internal sealed class QueueFlow
{
    internal QueueFlow(SubscriptionGroupFlow group, ISqsQueue queue, TimeSpan? visibilityTimeout)
    {
        Group = group;
        Queue = queue;
        VisibilityTimeout = visibilityTimeout;
        Tags =
        [
            new(JustSayingDiagnostics.SubscriptionGroupTag, group.Name),
            new(JustSayingDiagnostics.DestinationNameTag, queue.QueueName),
        ];
    }

    public SubscriptionGroupFlow Group { get; }

    public ISqsQueue Queue { get; }

    /// <summary>
    /// Gets the queue's visibility timeout, or <see langword="null"/> when JustSaying doesn't know it
    /// (a queue given by URL or ARN whose timeout was neither declared nor readable). Leases on such
    /// queues are not renewed.
    /// </summary>
    public TimeSpan? VisibilityTimeout { get; }

    public KeyValuePair<string, object>[] Tags { get; }
}

/// <summary>
/// Follows every message a subscription group receives, from receipt to completion, to:
/// <list type="bullet">
/// <item>limit how many the group has outstanding (<see cref="ReceiveCreditController"/>);</item>
/// <item>renew the visibility of messages still buffered or being handled, so SQS doesn't hand them
/// to another consumer while JustSaying still holds them;</item>
/// <item>report how long messages wait for a handler and how much of their lease that uses.</item>
/// </list>
/// </summary>
internal sealed class SubscriptionGroupFlow
{
    private static readonly ConcurrentDictionary<SubscriptionGroupFlow, byte> Running = new();

    // Report each running group's receive target. The meter is static, so one gauge covers them all.
    private static readonly ObservableGauge<int> ReceiveTarget =
        JustSayingDiagnostics.Meter.CreateObservableGauge(
            "justsaying.receive.target",
            () => Running.Keys
                .Where(flow => flow.Credits is not null)
                .Select(flow => new Measurement<int>(flow.Credits.Target, flow._groupTags)),
            unit: "{message}",
            description: "How many messages a subscription group currently allows to be received and not yet handled.");

    private const double LeaseUsedWarningThreshold = 0.5;
    private static readonly TimeSpan WarningInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<MessageLease, byte> _leases = new();
    private readonly List<QueueFlow> _queues = [];
    private readonly KeyValuePair<string, object>[] _groupTags;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private int _renewing;
    private Task _renewalPass = Task.CompletedTask;
    private long _lastLateRenewalWarning = long.MinValue;
    private long _lastRenewalFailureWarning = long.MinValue;
    private long _lastWarning = long.MinValue;

    public SubscriptionGroupFlow(
        string name,
        ReceiveCreditController credits,
        VisibilityRenewalOptions renewal,
        TimeProvider timeProvider,
        ILogger logger)
    {
        Name = name;
        Credits = credits;
        Renewal = renewal ?? VisibilityRenewalOptions.Disabled;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
        _groupTags = [new(JustSayingDiagnostics.SubscriptionGroupTag, name)];
    }

    public string Name { get; }

    /// <summary>Gets the controller limiting outstanding messages, if receives are demand-driven.</summary>
    public ReceiveCreditController Credits { get; }

    public VisibilityRenewalOptions Renewal { get; }

    /// <summary>Gets the number of messages being tracked: buffered or being handled.</summary>
    public int Tracked => _leases.Count;

    public QueueFlow AddQueue(ISqsQueue queue, TimeSpan? visibilityTimeout)
    {
        var flow = new QueueFlow(this, queue, visibilityTimeout is { } vt && vt > TimeSpan.Zero ? vt : null);
        _queues.Add(flow);
        return flow;
    }

    /// <summary>
    /// Waits until the group has room for more messages, then returns how many to ask SQS for.
    /// </summary>
    public async Task<int> AcquireReceiveAsync(int prefetch, CancellationToken cancellationToken)
        => Credits is null ? prefetch : await Credits.AcquireAsync(prefetch, cancellationToken).ConfigureAwait(false);

    /// <summary>Gives back credits reserved for a receive that failed.</summary>
    public void ReceiveFailed(int requested) => Credits?.Return(requested);

    /// <summary>
    /// Starts tracking the messages a receive returned, and gives back any credits it didn't use.
    /// </summary>
    public void Received(QueueFlow queue, int requested, IReadOnlyList<QueueMessageContext> contexts)
    {
        JustSayingDiagnostics.ReceiveRequested.Record(requested, queue.Tags);
        Credits?.Return(requested - contexts.Count);

        if (contexts.Count == 0)
        {
            return;
        }

        long now = _timeProvider.GetTimestamp();
        bool renew = Renewal.Enabled;

        foreach (var context in contexts)
        {
            var lease = new MessageLease(context, queue, now, queue.VisibilityTimeout, renew, _timeProvider);
            context.Lease = lease;
            _leases[lease] = 0;
        }

        JustSayingDiagnostics.MessagesBuffered.Add(contexts.Count, queue.Tags);
    }

    /// <summary>
    /// Records that a handler is about to start on a message.
    /// </summary>
    /// <returns>
    /// <see langword="false"/> if the message shouldn't be handled because SQS is known to have taken
    /// it back (renewing its visibility failed), so another copy is or will be delivered.
    /// </returns>
    public bool TryStartHandling(IQueueMessageContext context)
    {
        if ((context as QueueMessageContext)?.Lease is not { } lease || lease.Queue.Group != this)
        {
            return true;
        }

        long now = _timeProvider.GetTimestamp();
        var tags = lease.Queue.Tags;

        if (!lease.TryStartHandling(now))
        {
            // Lost while buffered (already counted as lost when renewing it failed), or released when
            // the group stopped. Only the first is still tracked, and still counted as buffered.
            if (Untrack(lease, handlerTime: null))
            {
                JustSayingDiagnostics.MessagesBuffered.Add(-1, tags);
            }

            return false;
        }

        JustSayingDiagnostics.MessagesBuffered.Add(-1, tags);
        JustSayingDiagnostics.MessagesInFlight.Add(1, tags);

        var wait = _timeProvider.GetElapsedTime(lease.ReceivedAt, now);
        JustSayingDiagnostics.MessageWaitDuration.Record(wait.TotalSeconds, tags);

        if (context.Message.Attributes?.TryGetValue(MessageSystemAttributeName.ApproximateReceiveCount, out var count) == true
            && long.TryParse(count, out long receiveCount))
        {
            JustSayingDiagnostics.MessageReceiveCount.Record(receiveCount, tags);
        }

        if (lease.VisibilityTimeout is { } vt)
        {
            double used = wait.TotalSeconds / vt.TotalSeconds;
            JustSayingDiagnostics.MessageLeaseUsed.Record(used, tags);

            if (lease.HasLapsed(now))
            {
                lease.LapseReported = true;
                // Not renewed, and its lease ran out while it waited: SQS may already have handed it out again.
                JustSayingDiagnostics.MessageLeasesLost.Add(1, WithStage(tags, "buffered"));
            }

            if (used > LeaseUsedWarningThreshold && !lease.IsRenewing)
            {
                WarnLeaseUsed(lease, wait, vt);
            }
        }

        return true;
    }

    /// <summary>
    /// Records that handling a message has finished, successfully or not.
    /// </summary>
    public void FinishHandling(IQueueMessageContext context, TimeSpan handlerTime)
    {
        if ((context as QueueMessageContext)?.Lease is not { } lease || lease.Queue.Group != this)
        {
            return;
        }

        var tags = lease.Queue.Tags;
        bool wasHandling = !lease.IsBuffered;
        long now = _timeProvider.GetTimestamp();
        bool lapsed = !lease.IsLost && !lease.LapseReported && lease.HasLapsed(now);

        if (Untrack(lease, handlerTime) && wasHandling)
        {
            JustSayingDiagnostics.MessagesInFlight.Add(-1, tags);

            if (lapsed)
            {
                JustSayingDiagnostics.MessageLeasesLost.Add(1, WithStage(tags, "handling"));
            }
        }
    }

    /// <summary>
    /// Renews leases until <paramref name="stoppingToken"/> is cancelled, then gives the messages still
    /// buffered back to SQS so other consumers can have them straight away.
    /// </summary>
    public async Task RunAsync(CancellationToken stoppingToken)
    {
        Running[this] = 0;
        GC.KeepAlive(ReceiveTarget);
        ITimer timer = null;

        try
        {
            if (Renewal.Enabled)
            {
                WarnUnknownVisibilityTimeouts();
            }

            if (Renewal.Enabled && RenewalInterval() is { } interval)
            {
                timer = _timeProvider.CreateTimer(_ => _ = RenewDueAsync(stoppingToken), null, interval, interval);
            }

            var stopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (stoppingToken.Register(() => stopped.TrySetResult(true)))
            {
                await stopped.Task.ConfigureAwait(false);
            }
        }
        finally
        {
            timer?.Dispose();

            // Let a renewal already sent finish (cancelled, it should be quick), so it can't extend a
            // lease after the message has been released below.
            await Task.WhenAny(Volatile.Read(ref _renewalPass), _timeProvider.DelayAsync(ReleaseTimeout)).ConfigureAwait(false);

            Running.TryRemove(this, out _);
            await ReleaseBufferedAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// How often to look for leases to renew: a sixth of the shortest visibility timeout, between one
    /// and five seconds.
    /// </summary>
    internal TimeSpan? RenewalInterval()
    {
        var shortest = _queues.Where(q => q.VisibilityTimeout is not null).Select(q => q.VisibilityTimeout.Value).DefaultIfEmpty().Min();
        if (shortest <= TimeSpan.Zero)
        {
            return null;
        }

        var interval = TimeSpan.FromTicks(shortest.Ticks / 6);
        if (interval < TimeSpan.FromSeconds(1)) interval = TimeSpan.FromSeconds(1);
        if (interval > TimeSpan.FromSeconds(5)) interval = TimeSpan.FromSeconds(5);
        return interval;
    }

    /// <summary>
    /// How much of a lease may remain before it is renewed: a third of the visibility timeout, and at
    /// least two renewal intervals so a slow tick can't miss it.
    /// </summary>
    internal TimeSpan RenewalThreshold(TimeSpan visibilityTimeout)
    {
        var threshold = TimeSpan.FromTicks(visibilityTimeout.Ticks / 3);
        var twoTicks = TimeSpan.FromTicks((RenewalInterval() ?? TimeSpan.Zero).Ticks * 2);
        return threshold > twoTicks ? threshold : twoTicks;
    }

    internal async Task RenewDueAsync(CancellationToken cancellationToken)
    {
        // One renewal pass at a time; a tick that lands while one is running is skipped.
        if (cancellationToken.IsCancellationRequested || Interlocked.CompareExchange(ref _renewing, 1, 0) != 0)
        {
            return;
        }

        var pass = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref _renewalPass, pass.Task);

        try
        {
            long now = _timeProvider.GetTimestamp();
            var due = _leases.Keys
                .Where(lease => lease.IsRenewing && IsDue(lease, now))
                .GroupBy(lease => lease.Queue);

            foreach (var queue in due)
            {
                var visibilityTimeout = queue.Key.VisibilityTimeout!.Value;
                foreach (var batch in queue.Chunk(10))
                {
                    // A batch that fails mustn't stop the rest of the pass: another queue in the group
                    // may be fine (one addressed by ARN may deny what the group's own queues allow).
                    try
                    {
                        await ChangeVisibilityAsync(queue.Key, batch, visibilityTimeout, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        JustSayingDiagnostics.VisibilityRenewals.Add(batch.Length, WithOutcome(queue.Key.Tags, "failed"));
                        WarnRenewalFailed(queue.Key, ex);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to renew message visibility for subscription group '{SubscriptionGroup}'.", Name);
        }
        finally
        {
            Volatile.Write(ref _renewing, 0);
            pass.TrySetResult(true);
        }
    }

    private bool IsDue(MessageLease lease, long now)
    {
        var visibilityTimeout = lease.VisibilityTimeout!.Value;
        var remaining = _timeProvider.GetElapsedTime(now, lease.VisibleUntil);
        if (remaining > RenewalThreshold(visibilityTimeout))
        {
            return false;
        }

        // Stop renewing once the next lease would run past the limit, so a stuck handler can't hold a
        // message for ever.
        var heldFor = _timeProvider.GetElapsedTime(lease.ReceivedAt, now);
        if (heldFor + visibilityTimeout > Renewal.MaxDuration)
        {
            lease.StopRenewing();
            return false;
        }

        return true;
    }

    private async Task ChangeVisibilityAsync(QueueFlow queue, MessageLease[] candidates, TimeSpan visibilityTimeout, CancellationToken cancellationToken)
    {
        var sent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var leases = candidates.Where(lease => lease.TryBeginRenewal(sent.Task)).ToArray();
            if (leases.Length > 0)
            {
                await ChangeVisibilityCoreAsync(queue, leases, visibilityTimeout, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            sent.TrySetResult(true);
        }
    }

    private async Task ChangeVisibilityCoreAsync(QueueFlow queue, MessageLease[] leases, TimeSpan visibilityTimeout, CancellationToken cancellationToken)
    {
        var entries = leases
            .Select((lease, i) => new ChangeMessageVisibilityBatchRequestEntry
            {
                Id = i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ReceiptHandle = lease.Context.Message.ReceiptHandle,
                VisibilityTimeout = (int)visibilityTimeout.TotalSeconds,
            })
            .ToList();

        long requestedAt = _timeProvider.GetTimestamp();
        var response = await queue.Queue.ChangeMessageVisibilityBatchAsync(queue.Queue.Uri.AbsoluteUri, entries, cancellationToken).ConfigureAwait(false);
        long confirmedAt = _timeProvider.GetTimestamp();
        long visibleUntil = requestedAt + MessageLease.ToTimestamp(visibilityTimeout, _timeProvider);
        TimeSpan? tightest = null;

        foreach (var success in response?.Successful ?? [])
        {
            var lease = leases[int.Parse(success.Id, System.Globalization.CultureInfo.InvariantCulture)];

            // How long the old lease still had to run when SQS confirmed the new one. A lease released
            // while the renewal was in flight no longer has an end to measure against.
            long oldVisibleUntil = lease.VisibleUntil;
            if (oldVisibleUntil != long.MaxValue)
            {
                var margin = _timeProvider.GetElapsedTime(confirmedAt, oldVisibleUntil);
                JustSayingDiagnostics.VisibilityRenewalMargin.Record(margin.TotalSeconds, queue.Tags);
                tightest = tightest is { } t && t < margin ? t : margin;
            }

            lease.Renewed(visibleUntil);
            JustSayingDiagnostics.VisibilityRenewals.Add(1, WithOutcome(queue.Tags, "renewed"));
        }

        if (tightest is { } tight && tight < (RenewalInterval() ?? TimeSpan.Zero))
        {
            WarnLateRenewal(queue, tight);
        }

        foreach (var failure in response?.Failed ?? [])
        {
            var lease = leases[int.Parse(failure.Id, System.Globalization.CultureInfo.InvariantCulture)];

            if (IsLostLease(failure))
            {
                // SQS has given the message to someone else.
                if (lease.IsRenewing && lease.TryMarkLost())
                {
                    JustSayingDiagnostics.MessageLeasesLost.Add(1, WithStage(queue.Tags, lease.IsBuffered ? "buffered" : "handling"));
                }

                JustSayingDiagnostics.VisibilityRenewals.Add(1, WithOutcome(queue.Tags, "lost"));
            }
            else
            {
                JustSayingDiagnostics.VisibilityRenewals.Add(1, WithOutcome(queue.Tags, "failed"));
                _logger.LogWarning(
                    "Failed to renew visibility of message with Id '{MessageId}' on queue '{QueueName}': {ErrorCode} {ErrorMessage}",
                    lease.Context.Message.MessageId,
                    queue.Queue.QueueName,
                    failure.Code,
                    failure.Message);
            }
        }
    }

    private void WarnUnknownVisibilityTimeouts()
    {
        var unknown = _queues.Where(queue => queue.VisibilityTimeout is null).Select(queue => queue.Queue.QueueName).ToList();
        if (unknown.Count == 0)
        {
            return;
        }

        _logger.LogWarning(
            "Subscription group '{SubscriptionGroup}' renews message visibility, but doesn't know the visibility timeout of {QueueNames}, " +
            "so messages from there won't be renewed and may be handed to another consumer while still being handled. " +
            "Declare the timeout on the subscription with WithVisibilityTimeout, or allow sqs:GetQueueAttributes so it can be read on startup.",
            Name,
            string.Join(", ", unknown.Select(name => $"'{name}'")));
    }

    private void WarnRenewalFailed(QueueFlow queue, Exception exception)
    {
        // Every tick with due messages fails the same way, so say it once a minute rather than every few seconds.
        long now = _timeProvider.GetTimestamp();
        long last = Volatile.Read(ref _lastRenewalFailureWarning);
        if (last != long.MinValue && _timeProvider.GetElapsedTime(last, now) < WarningInterval
            || Interlocked.CompareExchange(ref _lastRenewalFailureWarning, now, last) != last)
        {
            _logger.LogDebug(exception, "Failed to renew message visibility on queue '{QueueName}'.", queue.Queue.QueueName);
            return;
        }

        if (IsAccessDenied(exception))
        {
            _logger.LogWarning(
                exception,
                "Could not renew message visibility on queue '{QueueName}' in subscription group '{SubscriptionGroup}': access denied. " +
                "Renewal needs sqs:ChangeMessageVisibility on the queue. Until it is granted, messages held longer than the queue's visibility timeout " +
                "may be handed to another consumer while still being handled. To stop renewing instead, turn renewal off for the group with WithVisibilityRenewal(false).",
                queue.Queue.QueueName,
                Name);
        }
        else
        {
            _logger.LogWarning(
                exception,
                "Could not renew message visibility on queue '{QueueName}' in subscription group '{SubscriptionGroup}'.",
                queue.Queue.QueueName,
                Name);
        }
    }

    private static bool IsAccessDenied(Exception exception)
        => exception is AmazonSQSException sqs
           && (sqs.StatusCode == System.Net.HttpStatusCode.Forbidden
               || sqs.ErrorCode is "AccessDenied" or "AccessDeniedException");

    private static bool IsLostLease(BatchResultErrorEntry failure)
        => failure.SenderFault == true
           && (failure.Code is "ReceiptHandleIsInvalid" or "InvalidParameterValue"
               || failure.Code?.EndsWith("MessageNotInflight", StringComparison.Ordinal) == true);

    private async Task ReleaseBufferedAsync()
    {
        // Abandon the messages nobody started on, so they can't be started now, and make them visible
        // again at once rather than when their lease runs out. Those SQS has already taken back need
        // no release, but are abandoned too so they stop being tracked and counted as buffered.
        var abandoned = _leases.Keys.Where(lease => lease.IsBuffered && lease.TryAbandon()).ToList();
        if (abandoned.Count == 0)
        {
            return;
        }

        foreach (var lease in abandoned.Where(lease => lease.IsLost))
        {
            _leases.TryRemove(lease, out _);
            JustSayingDiagnostics.MessagesBuffered.Add(-1, lease.Queue.Tags);
        }

        abandoned.RemoveAll(lease => lease.IsLost);
        if (abandoned.Count == 0)
        {
            return;
        }

        using var timeout = _timeProvider.CreateTimeoutSource(ReleaseTimeout);

        foreach (var queue in abandoned.GroupBy(lease => lease.Queue))
        {
            foreach (var batch in queue.Chunk(10))
            {
                try
                {
                    var entries = batch
                        .Select((lease, i) => new ChangeMessageVisibilityBatchRequestEntry
                        {
                            Id = i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            ReceiptHandle = lease.Context.Message.ReceiptHandle,
                            VisibilityTimeout = 0,
                        })
                        .ToList();

                    await queue.Key.Queue.ChangeMessageVisibilityBatchAsync(queue.Key.Queue.Uri.AbsoluteUri, entries, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Could not release buffered messages on queue '{QueueName}' while stopping.", queue.Key.Queue.QueueName);
                }
            }

            JustSayingDiagnostics.MessagesBuffered.Add(-queue.Count(), queue.Key.Tags);
        }

        foreach (var lease in abandoned)
        {
            _leases.TryRemove(lease, out _);
        }

        _logger.LogInformation(
            "Released {MessageCount} buffered messages back to SQS as subscription group '{SubscriptionGroup}' stopped.",
            abandoned.Count,
            Name);
    }

    private bool Untrack(MessageLease lease, TimeSpan? handlerTime)
    {
        if (!lease.TryFinish())
        {
            return false;
        }

        _leases.TryRemove(lease, out _);
        Credits?.Complete(handlerTime);
        return true;
    }

    private void WarnLateRenewal(QueueFlow queue, TimeSpan margin)
    {
        long now = _timeProvider.GetTimestamp();
        long last = Volatile.Read(ref _lastLateRenewalWarning);
        if (last != long.MinValue && _timeProvider.GetElapsedTime(last, now) < WarningInterval)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _lastLateRenewalWarning, now, last) != last)
        {
            return;
        }

        _logger.LogWarning(
            "Renewed the visibility of a message on queue '{QueueName}' in subscription group '{SubscriptionGroup}' with only {MarginSeconds:0.0}s of its lease left. " +
            "Renewals are running late, so SQS may deliver messages again while they are still being handled. " +
            "This usually means the thread pool is starved, for example by handlers that block on asynchronous work; consider raising ThreadPool.SetMinThreads, or raising the queue's visibility timeout.",
            queue.Queue.QueueName,
            Name,
            margin.TotalSeconds);
    }

    private void WarnLeaseUsed(MessageLease lease, TimeSpan wait, TimeSpan visibilityTimeout)
    {
        long now = _timeProvider.GetTimestamp();
        long last = Volatile.Read(ref _lastWarning);
        if (last != long.MinValue && _timeProvider.GetElapsedTime(last, now) < WarningInterval)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _lastWarning, now, last) != last)
        {
            return;
        }

        _logger.LogWarning(
            "A message on queue '{QueueName}' waited {WaitSeconds:0.0}s for a handler in subscription group '{SubscriptionGroup}', over half its {VisibilityTimeoutSeconds:0}s visibility timeout. " +
            "SQS may deliver it again before it is handled. Enable visibility renewal for the group, or raise the queue's visibility timeout.",
            lease.Queue.Queue.QueueName,
            wait.TotalSeconds,
            Name,
            visibilityTimeout.TotalSeconds);
    }

    private static KeyValuePair<string, object>[] WithStage(KeyValuePair<string, object>[] tags, string stage)
        => [.. tags, new("justsaying.lease.stage", stage)];

    private static KeyValuePair<string, object>[] WithOutcome(KeyValuePair<string, object>[] tags, string outcome)
        => [.. tags, new("justsaying.renewal.outcome", outcome)];
}
