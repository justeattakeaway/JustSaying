namespace JustSaying.Messaging.Channels.Flow;

/// <summary>
/// Decides how many messages a subscription group may have outstanding (received but not yet
/// handled) and makes the receive loops wait until there is room.
/// </summary>
/// <remarks>
/// <para>
/// The target is the concurrency limit plus some headroom, so a worker that finishes finds the next
/// message already waiting. The headroom is sized from how long handlers take, so that a message
/// waits no longer than <c>targetWait</c> for a worker:
/// <c>target = C + clamp(C × targetWait ÷ averageHandlerTime, 0, maxHeadroom)</c>.
/// Fast handlers get plenty of headroom; slow ones get little, so messages don't sit in memory
/// while their visibility timeout runs out.
/// </para>
/// <para>
/// Until the first handler completes there is no average, so the target is <c>C + prefetch</c>.
/// </para>
/// </remarks>
internal sealed class ReceiveCreditController
{
    internal const double TargetWaitFraction = 0.25;
    internal const int DefaultMaxHeadroom = 100;
    private const double Smoothing = 0.1;

    private readonly object _lock = new();
    private readonly int _concurrency;
    private readonly int _prefetch;
    private readonly TimeSpan _targetWait;
    private readonly int _maxHeadroom;
    private int? _fixedTarget;

    private TaskCompletionSource<bool> _changed = NewSignal();
    private int _outstanding;
    private double? _averageHandlerSeconds;

    /// <summary>
    /// Creates a controller for a group that runs <paramref name="concurrency"/> handlers at once.
    /// </summary>
    public ReceiveCreditController(int concurrency, int prefetch, TimeSpan targetWait, int maxHeadroom = DefaultMaxHeadroom)
    {
        if (concurrency < 1) throw new ArgumentOutOfRangeException(nameof(concurrency));
        if (prefetch < 1) throw new ArgumentOutOfRangeException(nameof(prefetch));

        _concurrency = concurrency;
        _prefetch = prefetch;
        _targetWait = targetWait;
        _maxHeadroom = maxHeadroom;
    }

    /// <summary>
    /// Creates a controller for a group limited to <paramref name="messagesPerSecond"/>: messages wait
    /// for the rate rather than for a worker, so the target is how many the rate gets through in
    /// <paramref name="targetWait"/>.
    /// </summary>
    public static ReceiveCreditController ForRate(int messagesPerSecond, int prefetch, TimeSpan targetWait)
    {
        var target = Math.Max(prefetch, (int)Math.Floor(messagesPerSecond * targetWait.TotalSeconds));
        var controller = new ReceiveCreditController(messagesPerSecond, prefetch, targetWait);
        controller._fixedTarget = target;
        return controller;
    }

    /// <summary>Gets the number of messages the group may currently have outstanding.</summary>
    public int Target
    {
        get
        {
            lock (_lock)
            {
                return TargetCore();
            }
        }
    }

    /// <summary>Gets the number of messages received or being received and not yet completed.</summary>
    public int Outstanding => Volatile.Read(ref _outstanding);

    /// <summary>Gets the smoothed handler time, once a handler has completed.</summary>
    public TimeSpan? AverageHandlerTime
    {
        get
        {
            lock (_lock)
            {
                return _averageHandlerSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null;
            }
        }
    }

    /// <summary>
    /// Waits until the group has room, then reserves up to <paramref name="max"/> messages.
    /// </summary>
    /// <returns>The number reserved, at least one. Give back any not received with <see cref="Return"/>.</returns>
    public async Task<int> AcquireAsync(int max, CancellationToken cancellationToken)
    {
        while (true)
        {
            Task changed;
            lock (_lock)
            {
                int available = TargetCore() - _outstanding;
                if (available > 0)
                {
                    int reserved = Math.Min(max, available);
                    _outstanding += reserved;
                    return reserved;
                }

                changed = _changed.Task;
            }

#if NET8_0_OR_GREATER
            await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
#else
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellationToken.Register(() => cancelled.TrySetCanceled(cancellationToken)))
            {
                await (await Task.WhenAny(changed, cancelled.Task).ConfigureAwait(false)).ConfigureAwait(false);
            }
#endif
        }
    }

    /// <summary>Gives back reserved credits that were not used, for example by a short receive.</summary>
    public void Return(int count)
    {
        if (count <= 0)
        {
            return;
        }

        lock (_lock)
        {
            _outstanding -= count;
        }

        Signal();
    }

    /// <summary>
    /// Records that a message is done with. Pass the handler time when a handler ran, so the target
    /// follows how long handling takes.
    /// </summary>
    public void Complete(TimeSpan? handlerTime)
    {
        lock (_lock)
        {
            _outstanding--;

            if (handlerTime is { } time)
            {
                double seconds = Math.Max(time.TotalSeconds, 0);
                _averageHandlerSeconds = _averageHandlerSeconds is { } average
                    ? average + Smoothing * (seconds - average)
                    : seconds;
            }
        }

        Signal();
    }

    private int TargetCore()
    {
        if (_fixedTarget is { } fixedTarget)
        {
            return fixedTarget;
        }

        if (_averageHandlerSeconds is not { } average)
        {
            return _concurrency + _prefetch;
        }

        double headroom = average <= 0
            ? _maxHeadroom
            : Math.Floor(_concurrency * _targetWait.TotalSeconds / average);

        return _concurrency + (int)Math.Max(0, Math.Min(_maxHeadroom, headroom));
    }

    private void Signal()
    {
        TaskCompletionSource<bool> previous;
        lock (_lock)
        {
            previous = _changed;
            _changed = NewSignal();
        }

        previous.TrySetResult(true);
    }

    private static TaskCompletionSource<bool> NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
