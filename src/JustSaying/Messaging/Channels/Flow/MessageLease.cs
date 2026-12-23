using JustSaying.Messaging.Channels.Context;

namespace JustSaying.Messaging.Channels.Flow;

/// <summary>
/// Tracks one received copy of a message from receipt to completion: when it arrived, how long SQS
/// will keep it hidden from other consumers, and whether JustSaying should keep renewing that.
/// </summary>
internal sealed class MessageLease
{
    private const int Buffered = 0;
    private const int Handling = 1;
    private const int Finished = 2;

    private int _stage = Buffered;
    private int _renewing;
    private int _lost;
    private long _visibleUntil;
    private Task _renewal = Task.CompletedTask;
    private readonly TimeProvider _timeProvider;
    private long _released;

    public MessageLease(QueueMessageContext context, QueueFlow queue, long receivedAt, TimeSpan? visibilityTimeout, bool renew, TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
        Context = context;
        Queue = queue;
        ReceivedAt = receivedAt;
        VisibilityTimeout = visibilityTimeout;
        _renewing = renew && visibilityTimeout is not null ? 1 : 0;
        _visibleUntil = visibilityTimeout is { } vt ? receivedAt + ToTimestamp(vt, timeProvider) : long.MaxValue;
    }

    public QueueMessageContext Context { get; }

    public QueueFlow Queue { get; }

    /// <summary>Gets the timestamp the message was received at.</summary>
    public long ReceivedAt { get; }

    /// <summary>
    /// Gets the visibility timeout of the queue the message came from, or <see langword="null"/> if it
    /// is not known.
    /// </summary>
    public TimeSpan? VisibilityTimeout { get; }

    /// <summary>Gets the timestamp a handler started on the message, if one has.</summary>
    public long? DispatchedAt { get; private set; }

    /// <summary>Gets the timestamp the message's current lease ends at.</summary>
    public long VisibleUntil => Volatile.Read(ref _visibleUntil);

    /// <summary>Gets or sets whether the lease has been reported as lapsed.</summary>
    public bool LapseReported { get; set; }

    public bool IsBuffered => Volatile.Read(ref _stage) == Buffered;

    public bool IsFinished => Volatile.Read(ref _stage) == Finished;

    /// <summary>Gets whether JustSaying should keep extending the message's visibility.</summary>
    public bool IsRenewing => Volatile.Read(ref _renewing) == 1 && !IsFinished && !IsLost;

    /// <summary>Gets whether SQS is known to have taken the message back.</summary>
    public bool IsLost => Volatile.Read(ref _lost) == 1;

    /// <summary>Moves the lease from buffered to being handled.</summary>
    /// <returns><see langword="false"/> if the lease is already lost or finished.</returns>
    public bool TryStartHandling(long now)
    {
        if (IsLost || Interlocked.CompareExchange(ref _stage, Handling, Buffered) != Buffered)
        {
            return false;
        }

        DispatchedAt = now;
        return true;
    }

    /// <summary>Marks the lease finished.</summary>
    /// <returns><see langword="true"/> the first time it is called.</returns>
    public bool TryFinish()
    {
        StopRenewing();
        return Interlocked.Exchange(ref _stage, Finished) != Finished;
    }

    /// <summary>Stops automatic renewal.</summary>
    public void StopRenewing() => Volatile.Write(ref _renewing, 0);

    /// <summary>
    /// Takes the message's visibility out of JustSaying's hands, because it is about to be set
    /// explicitly (for example by a back-off) or the message deleted. Renewal stops, and the returned
    /// task completes once any renewal already sent has finished, so it can't land afterwards and
    /// undo the change.
    /// </summary>
    public Task ReleaseVisibilityAsync()
    {
        Interlocked.Exchange(ref _renewing, 0);

        // Remember whether the lease had already run out when JustSaying let go of it.
        long now = _timeProvider.GetTimestamp();
        long visibleUntil = Interlocked.Exchange(ref _visibleUntil, long.MaxValue);
        if (visibleUntil != long.MaxValue)
        {
            Interlocked.CompareExchange(ref _released, now > visibleUntil ? 2 : 1, 0);
        }

        return Volatile.Read(ref _renewal);
    }

    /// <summary>
    /// Gets whether the lease ran out while JustSaying held the message: before its visibility was
    /// released, or by <paramref name="now"/> if it still holds it.
    /// </summary>
    public bool HasLapsed(long now) => Volatile.Read(ref _released) switch
    {
        1 => false,
        2 => true,
        _ => now > VisibleUntil,
    };

    /// <summary>
    /// Records that a renewal is being sent for this lease.
    /// </summary>
    /// <returns><see langword="false"/> if the lease should no longer be renewed.</returns>
    public bool TryBeginRenewal(Task renewal)
    {
        // The exchange is a full fence, pairing with the one in ReleaseVisibilityAsync: either this
        // sees renewal stopped, or ReleaseVisibilityAsync sees and waits for this renewal.
        Interlocked.Exchange(ref _renewal, renewal);
        return IsRenewing;
    }

    /// <summary>Finishes a lease no handler has started on, so none can.</summary>
    /// <returns><see langword="true"/> if the lease was still buffered.</returns>
    public bool TryAbandon()
    {
        StopRenewing();
        return Interlocked.CompareExchange(ref _stage, Finished, Buffered) == Buffered;
    }

    public void Renewed(long visibleUntil)
    {
        if (IsRenewing)
        {
            Volatile.Write(ref _visibleUntil, visibleUntil);
        }
    }

    /// <summary>Marks the lease lost.</summary>
    /// <returns><see langword="true"/> the first time it is called.</returns>
    public bool TryMarkLost()
    {
        StopRenewing();
        return Interlocked.Exchange(ref _lost, 1) == 0;
    }

    internal static long ToTimestamp(TimeSpan duration, TimeProvider timeProvider)
        => (long)(duration.Ticks * ((double)timeProvider.TimestampFrequency / TimeSpan.TicksPerSecond));
}
