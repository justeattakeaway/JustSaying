using Amazon.SQS;
using Amazon.SQS.Model;
using JustSaying.AwsTools.MessageHandling;
using JustSaying.Messaging.Channels.Context;
using JustSaying.Messaging.Channels.Flow;
using JustSaying.UnitTests.Messaging.Channels.SubscriptionGroupTests;
using JustSaying.Messaging.Monitoring;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

namespace JustSaying.UnitTests.Messaging.Channels.Flow;

/// <summary>
/// Renewal of the visibility of messages a subscription group holds. With a 30 second visibility
/// timeout the group checks every 5 seconds and renews a lease once 10 seconds or less remain.
/// </summary>
public class SubscriptionGroupFlowTests
{
    private static readonly TimeSpan VisibilityTimeout = TimeSpan.FromSeconds(30);

    private readonly FakeTimeProvider _clock = new();
    private readonly FakeSqsQueue _queue = new(_ => Task.FromResult(Enumerable.Empty<Message>()));
    private readonly CancellationTokenSource _stop = new();

    [Test]
    public async Task A_Buffered_Message_Is_Renewed_Before_Its_Lease_Runs_Out()
    {
        var (flow, queue) = CreateFlow();
        var run = flow.RunAsync(_stop.Token);
        Receive(flow, queue, "m1");

        Advance(TimeSpan.FromSeconds(15));
        _queue.ChangeMessageVisibilityBatchRequests.ShouldBeEmpty();

        Advance(TimeSpan.FromSeconds(5));
        var renewal = _queue.ChangeMessageVisibilityBatchRequests.ShouldHaveSingleItem();
        renewal.ReceiptHandle.ShouldBe("m1");
        renewal.VisibilityTimeoutInSeconds.ShouldBe(30);

        // The renewed lease lasts until 50s, so the next is due at 40s
        Advance(TimeSpan.FromSeconds(15));
        _queue.ChangeMessageVisibilityBatchRequests.Count.ShouldBe(1);
        Advance(TimeSpan.FromSeconds(5));
        _queue.ChangeMessageVisibilityBatchRequests.Count.ShouldBe(2);

        await StopAsync(run);
    }

    [Test]
    public async Task A_Message_Being_Handled_Is_Renewed_Until_It_Finishes()
    {
        var (flow, queue) = CreateFlow();
        var run = flow.RunAsync(_stop.Token);
        var context = Receive(flow, queue, "m1");
        flow.TryStartHandling(context).ShouldBeTrue();

        Advance(TimeSpan.FromSeconds(20));
        _queue.ChangeMessageVisibilityBatchRequests.Count.ShouldBe(1);

        flow.FinishHandling(context, TimeSpan.FromSeconds(20));
        Advance(TimeSpan.FromMinutes(2));

        _queue.ChangeMessageVisibilityBatchRequests.Count.ShouldBe(1);
        flow.Tracked.ShouldBe(0);
        await StopAsync(run);
    }

    [Test]
    public async Task Renewal_Stops_Once_The_Next_Lease_Would_Pass_The_Maximum()
    {
        var (flow, queue) = CreateFlow(maxRenewal: TimeSpan.FromSeconds(60));
        var run = flow.RunAsync(_stop.Token);
        Receive(flow, queue, "m1");

        // Renewed at 20s to 50s; at 40s another lease would run to 70s, past the 60s maximum
        Advance(TimeSpan.FromMinutes(5));

        _queue.ChangeMessageVisibilityBatchRequests.Count.ShouldBe(1);
        await StopAsync(run);
    }

    [Test]
    public async Task Messages_On_A_Queue_With_An_Unknown_Visibility_Timeout_Are_Not_Renewed()
    {
        var (flow, queue) = CreateFlow(knownVisibilityTimeout: false);
        var run = flow.RunAsync(_stop.Token);
        Receive(flow, queue, "m1");

        Advance(TimeSpan.FromMinutes(5));

        _queue.ChangeMessageVisibilityBatchRequests.ShouldBeEmpty();
        await StopAsync(run);
    }

    [Test]
    public async Task Renewal_Can_Be_Turned_Off()
    {
        var (flow, queue) = CreateFlow(renew: false);
        var run = flow.RunAsync(_stop.Token);
        Receive(flow, queue, "m1");

        Advance(TimeSpan.FromMinutes(5));

        _queue.ChangeMessageVisibilityBatchRequests.ShouldBeEmpty();
        await StopAsync(run);
    }

    [Test]
    public async Task A_Buffered_Message_Whose_Lease_Was_Lost_Is_Not_Handled()
    {
        _queue.ChangeMessageVisibilityBatchResponder = entries => Task.FromResult(new ChangeMessageVisibilityBatchResponse
        {
            Successful = [],
            Failed = [.. entries.Select(entry => new BatchResultErrorEntry { Id = entry.Id, Code = "ReceiptHandleIsInvalid", SenderFault = true })],
        });

        var (flow, queue) = CreateFlow();
        var run = flow.RunAsync(_stop.Token);
        var context = Receive(flow, queue, "m1");

        Advance(TimeSpan.FromSeconds(20));

        flow.TryStartHandling(context).ShouldBeFalse();
        flow.Tracked.ShouldBe(0);
        flow.Credits.Outstanding.ShouldBe(0);

        // Not retried once lost
        Advance(TimeSpan.FromMinutes(1));
        _queue.ChangeMessageVisibilityBatchRequests.Count.ShouldBe(1);
        await StopAsync(run);
    }

    [Test]
    public async Task A_Buffered_Message_Whose_Lease_Was_Lost_Is_No_Longer_Counted_As_Buffered_Once_Skipped()
    {
        LoseEveryRenewal();

        string group = $"lost-skipped-{Guid.NewGuid():N}";
        using var buffered = new MetricCollector<long>(JustSayingDiagnostics.Meter, "justsaying.messages.buffered");
        var (flow, queue) = CreateFlow(name: group);
        var run = flow.RunAsync(_stop.Token);
        var context = Receive(flow, queue, "m1");
        SumFor(buffered, group).ShouldBe(1);

        Advance(TimeSpan.FromSeconds(20));
        flow.TryStartHandling(context).ShouldBeFalse();

        SumFor(buffered, group).ShouldBe(0);
        await StopAsync(run);
        SumFor(buffered, group).ShouldBe(0);
    }

    [Test]
    public async Task A_Buffered_Message_Whose_Lease_Was_Lost_Is_No_Longer_Counted_Or_Tracked_Once_Stopped()
    {
        LoseEveryRenewal();

        string group = $"lost-stopped-{Guid.NewGuid():N}";
        using var buffered = new MetricCollector<long>(JustSayingDiagnostics.Meter, "justsaying.messages.buffered");
        var (flow, queue) = CreateFlow(name: group);
        var run = flow.RunAsync(_stop.Token);
        var context = Receive(flow, queue, "m1");

        Advance(TimeSpan.FromSeconds(20));
        await StopAsync(run);

        SumFor(buffered, group).ShouldBe(0);
        flow.Tracked.ShouldBe(0);

        // SQS already took it back, so there's nothing to release
        _queue.ChangeMessageVisibilityBatchRequests.Select(r => r.VisibilityTimeoutInSeconds).ShouldBe([30]);
        flow.TryStartHandling(context).ShouldBeFalse();
        SumFor(buffered, group).ShouldBe(0);
    }

    [Test]
    public async Task A_Renewal_That_Fails_For_Another_Reason_Is_Retried()
    {
        bool fail = true;
        _queue.ChangeMessageVisibilityBatchResponder = entries => Task.FromResult(new ChangeMessageVisibilityBatchResponse
        {
            Successful = fail ? [] : [.. entries.Select(entry => new ChangeMessageVisibilityBatchResultEntry { Id = entry.Id })],
            Failed = fail ? [.. entries.Select(entry => new BatchResultErrorEntry { Id = entry.Id, Code = "InternalError", SenderFault = false })] : [],
        });

        var (flow, queue) = CreateFlow();
        var run = flow.RunAsync(_stop.Token);
        var context = Receive(flow, queue, "m1");

        Advance(TimeSpan.FromSeconds(20));
        fail = false;
        Advance(TimeSpan.FromSeconds(5));

        _queue.ChangeMessageVisibilityBatchRequests.Count.ShouldBe(2);
        flow.TryStartHandling(context).ShouldBeTrue();
        await StopAsync(run);
    }

    [Test]
    public async Task A_Visibility_Change_Waits_For_A_Renewal_In_Flight_And_Is_Not_Overwritten()
    {
        var renewalSent = new TaskCompletionSource();
        var renewalResponse = new TaskCompletionSource<ChangeMessageVisibilityBatchResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.ChangeMessageVisibilityBatchResponder = entries =>
        {
            renewalSent.TrySetResult();
            return renewalResponse.Task;
        };

        var (flow, queue) = CreateFlow();
        var run = flow.RunAsync(_stop.Token);
        var context = Receive(flow, queue, "m1");
        flow.TryStartHandling(context).ShouldBeTrue();

        Advance(TimeSpan.FromSeconds(20));
        await renewalSent.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // A back-off sets the visibility while the renewal is still on its way
        var backOff = context.UpdateMessageVisibilityTimeout(TimeSpan.FromMinutes(10), CancellationToken.None);
        await Task.Yield();
        backOff.IsCompleted.ShouldBeFalse();
        _queue.ChangeMessageVisibilityRequests.ShouldBeEmpty();

        renewalResponse.SetResult(new ChangeMessageVisibilityBatchResponse
        {
            Successful = [new ChangeMessageVisibilityBatchResultEntry { Id = "0" }],
            Failed = [],
        });
        await backOff.WaitAsync(TimeSpan.FromSeconds(10));

        _queue.ChangeMessageVisibilityRequests.ShouldHaveSingleItem().VisibilityTimeoutInSeconds.ShouldBe(600);

        // And the group leaves the message alone from then on
        Advance(TimeSpan.FromMinutes(5));
        _queue.ChangeMessageVisibilityBatchRequests.Count.ShouldBe(1);
        await StopAsync(run);
    }

    [Test]
    public async Task A_Deleted_Message_Is_No_Longer_Renewed()
    {
        var (flow, queue) = CreateFlow();
        var run = flow.RunAsync(_stop.Token);
        var context = Receive(flow, queue, "m1");
        flow.TryStartHandling(context).ShouldBeTrue();

        await context.DeleteMessage(CancellationToken.None);
        Advance(TimeSpan.FromMinutes(5));

        _queue.ChangeMessageVisibilityBatchRequests.ShouldBeEmpty();
        await StopAsync(run);
    }

    [Test]
    public async Task Stopping_Gives_Buffered_Messages_Back_To_Sqs()
    {
        var (flow, queue) = CreateFlow();
        var run = flow.RunAsync(_stop.Token);
        var handling = Receive(flow, queue, "handling");
        var buffered = Receive(flow, queue, "buffered");
        flow.TryStartHandling(handling).ShouldBeTrue();

        await StopAsync(run);

        var release = _queue.ChangeMessageVisibilityBatchRequests.ShouldHaveSingleItem();
        release.ReceiptHandle.ShouldBe("buffered");
        release.VisibilityTimeoutInSeconds.ShouldBe(0);

        // A worker that picks up the released message afterwards must leave it
        flow.TryStartHandling(buffered).ShouldBeFalse();
    }

    [Test]
    public async Task Stopping_Waits_For_A_Renewal_In_Flight_Before_Releasing()
    {
        var renewal = new TaskCompletionSource<ChangeMessageVisibilityBatchResponse>();
        var respond = _queue.ChangeMessageVisibilityBatchResponder;
        _queue.ChangeMessageVisibilityBatchResponder = entries => entries[0].VisibilityTimeout == 0 ? respond(entries) : renewal.Task;

        var (flow, queue) = CreateFlow();
        var run = flow.RunAsync(_stop.Token);
        Receive(flow, queue, "m1");
        Advance(TimeSpan.FromSeconds(20));
        _queue.ChangeMessageVisibilityBatchRequests.ShouldHaveSingleItem().VisibilityTimeoutInSeconds.ShouldBe(30);

        await _stop.CancelAsync();

        // Stopping resumes asynchronously: give it a moment to release, which it must not do while
        // the renewal could still land afterwards and undo it.
        await Task.WhenAny(run, Task.Delay(TimeSpan.FromMilliseconds(250)));
        _queue.ChangeMessageVisibilityBatchRequests.Count.ShouldBe(1);
        run.IsCompleted.ShouldBeFalse();

        renewal.SetResult(new ChangeMessageVisibilityBatchResponse { Successful = [new() { Id = "0" }], Failed = [] });
        await run.WaitAsync(TimeSpan.FromSeconds(10));

        _queue.ChangeMessageVisibilityBatchRequests.Select(r => r.VisibilityTimeoutInSeconds).ShouldBe([30, 0]);
    }

    [Test]
    public async Task A_Late_Renewal_Is_Measured_And_Warned_About()
    {
        TaskCompletionSource<ChangeMessageVisibilityBatchResponse> late = null;
        var respond = _queue.ChangeMessageVisibilityBatchResponder;
        _queue.ChangeMessageVisibilityBatchResponder = entries => late?.Task ?? respond(entries);

        string group = $"late-{Guid.NewGuid():N}";
        using var margins = new MetricCollector<double>(JustSayingDiagnostics.Meter, "justsaying.visibility.renewal.margin");
        var logger = new FakeLogger();
        var (flow, queue) = CreateFlow(name: group, logger: logger);
        var run = flow.RunAsync(_stop.Token);
        Receive(flow, queue, "m1");

        // Renewed on time at 20s, with 10s of the lease left
        Advance(TimeSpan.FromSeconds(20));
        MarginsFor(margins, group).ShouldBe([10]);
        logger.Collector.GetSnapshot().ShouldBeEmpty();

        // The next is sent at 40s, but SQS only confirms it at 49s, a second before the lease ends
        late = new();
        Advance(TimeSpan.FromSeconds(20));
        Advance(TimeSpan.FromSeconds(9));
        late.SetResult(new ChangeMessageVisibilityBatchResponse { Successful = [new() { Id = "0" }], Failed = [] });

        MarginsFor(margins, group).ShouldBe([10, 1]);
        var warning = logger.Collector.GetSnapshot().ShouldHaveSingleItem();
        warning.Level.ShouldBe(LogLevel.Warning);
        warning.Message.ShouldContain("only 1.0s of its lease left");

        late = null;
        await StopAsync(run);
    }

    [Test]
    public async Task A_Queue_With_An_Unknown_Visibility_Timeout_Is_Warned_About_When_Renewal_Is_On()
    {
        var logger = new FakeLogger();
        var (flow, _) = CreateFlow(knownVisibilityTimeout: false, logger: logger);
        var run = flow.RunAsync(_stop.Token);

        var warning = logger.Collector.GetSnapshot().ShouldHaveSingleItem();
        warning.Level.ShouldBe(LogLevel.Warning);
        warning.Message.ShouldContain("doesn't know the visibility timeout of 'fake-queue-name'");
        await StopAsync(run);

        var quiet = new FakeLogger();
        var (unrenewed, _) = CreateFlow(knownVisibilityTimeout: false, renew: false, logger: quiet);
        using var stop = new CancellationTokenSource();
        var other = unrenewed.RunAsync(stop.Token);
        await stop.CancelAsync();
        await other.WaitAsync(TimeSpan.FromSeconds(10));
        quiet.Collector.Count.ShouldBe(0);
    }

    [Test]
    public async Task A_Queue_That_Denies_Renewal_Does_Not_Stop_Another_Queue_Being_Renewed()
    {
        var denied = new FakeSqsQueue(_ => Task.FromResult(Enumerable.Empty<Message>()), "denied-queue")
        {
            ChangeMessageVisibilityBatchResponder = _ => Task.FromException<ChangeMessageVisibilityBatchResponse>(
                new AmazonSQSException("not authorized") { ErrorCode = "AccessDenied", StatusCode = System.Net.HttpStatusCode.Forbidden }),
        };

        var logger = new FakeLogger();
        var (flow, queue) = CreateFlow(logger: logger);
        var deniedQueue = flow.AddQueue(denied, VisibilityTimeout);
        var run = flow.RunAsync(_stop.Token);

        // Whichever queue the pass reaches first, the other must still be renewed
        Receive(flow, deniedQueue, "d1");
        Receive(flow, queue, "m1");

        Advance(TimeSpan.FromSeconds(20));
        _queue.ChangeMessageVisibilityBatchRequests.ShouldHaveSingleItem().ReceiptHandle.ShouldBe("m1");

        // The denied message is retried every tick, but the warning is given once a minute
        Advance(TimeSpan.FromSeconds(30));
        _queue.ChangeMessageVisibilityBatchRequests.Count.ShouldBe(2);
        var warnings = logger.Collector.GetSnapshot().Where(r => r.Level == LogLevel.Warning).ToList();
        warnings.ShouldHaveSingleItem().Message.ShouldContain("access denied");
        warnings[0].Message.ShouldContain("'denied-queue'");
        warnings[0].Message.ShouldContain("sqs:ChangeMessageVisibility");

        await StopAsync(run);
    }

    private void LoseEveryRenewal()
        => _queue.ChangeMessageVisibilityBatchResponder = entries => Task.FromResult(new ChangeMessageVisibilityBatchResponse
        {
            Successful = [],
            Failed = [.. entries.Select(entry => new BatchResultErrorEntry { Id = entry.Id, Code = "ReceiptHandleIsInvalid", SenderFault = true })],
        });

    private static long SumFor(MetricCollector<long> collector, string group)
        => collector.GetMeasurementSnapshot()
            .Where(m => Equals(m.Tags[JustSayingDiagnostics.SubscriptionGroupTag], group))
            .Sum(m => m.Value);

    private static double[] MarginsFor(MetricCollector<double> collector, string group)
        => [.. collector.GetMeasurementSnapshot()
            .Where(m => Equals(m.Tags[JustSayingDiagnostics.SubscriptionGroupTag], group))
            .Select(m => Math.Round(m.Value, 3))];

    private (SubscriptionGroupFlow Flow, QueueFlow Queue) CreateFlow(
        bool knownVisibilityTimeout = true,
        bool renew = true,
        TimeSpan? maxRenewal = null,
        string name = "test-group",
        ILogger logger = null)
    {
        var flow = new SubscriptionGroupFlow(
            name,
            new ReceiveCreditController(concurrency: 1, prefetch: 10, TimeSpan.FromSeconds(7.5)),
            new VisibilityRenewalOptions(renew, maxRenewal ?? TimeSpan.FromMinutes(15)),
            _clock,
            logger ?? NullLogger.Instance);

        return (flow, flow.AddQueue(_queue, knownVisibilityTimeout ? VisibilityTimeout : null));
    }

    /// <summary>
    /// Moves the clock on a second at a time, as real time would pass, so the renewal timer sees each tick.
    /// </summary>
    private void Advance(TimeSpan duration)
    {
        for (var passed = TimeSpan.Zero; passed < duration; passed += TimeSpan.FromSeconds(1))
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
        }
    }

    private QueueMessageContext Receive(SubscriptionGroupFlow flow, QueueFlow queue, string receiptHandle)
    {
        var reader = new SqsQueueReader(_queue, messageConverter: null);
        var context = reader.ToMessageContext(new Message { MessageId = receiptHandle, ReceiptHandle = receiptHandle });
        flow.AcquireReceiveAsync(1, CancellationToken.None).IsCompletedSuccessfully.ShouldBeTrue();
        flow.Received(queue, 1, [context]);
        return context;
    }

    private async Task StopAsync(Task run)
    {
        await _stop.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
