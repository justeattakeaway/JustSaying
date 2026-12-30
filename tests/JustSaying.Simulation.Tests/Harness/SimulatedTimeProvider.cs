namespace JustSaying.Simulation.Tests.Harness;

/// <summary>
/// A virtual clock for simulations. Time only moves when <see cref="AdvanceTo"/> is called, and
/// unlike <c>FakeTimeProvider</c> it can say when the next timer is due, so a driver can jump
/// straight from one event to the next instead of ticking through idle time.
/// </summary>
/// <remarks>
/// Timer callbacks run synchronously on the thread that advances the clock, in due-time order, with
/// the clock set to each timer's due time as it fires.
/// </remarks>
public sealed class SimulatedTimeProvider : TimeProvider
{
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly Lock _lock = new();
    private readonly HashSet<SimulatedTimer> _timers = [];
    private long _now; // ticks since Epoch

    public TimeSpan Elapsed => TimeSpan.FromTicks(Volatile.Read(ref _now));

    public override DateTimeOffset GetUtcNow() => Epoch + Elapsed;

    public override long GetTimestamp() => Volatile.Read(ref _now);

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    /// <summary>
    /// Gets the time the earliest active timer is due, or <see langword="null"/> when none is.
    /// </summary>
    public TimeSpan? NextDue
    {
        get
        {
            lock (_lock)
            {
                long? next = null;
                foreach (var timer in _timers)
                {
                    if (timer.DueAt is { } due && (next is null || due < next))
                    {
                        next = due;
                    }
                }

                return next is { } ticks ? TimeSpan.FromTicks(ticks) : null;
            }
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new SimulatedTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>
    /// Moves the clock forward to <paramref name="target"/>, firing every timer due on the way.
    /// </summary>
    public void AdvanceTo(TimeSpan target)
    {
        while (true)
        {
            SimulatedTimer? due = null;
            lock (_lock)
            {
                foreach (var timer in _timers)
                {
                    if (timer.DueAt is { } at && at <= target.Ticks && (due is null || at < due.DueAt))
                    {
                        due = timer;
                    }
                }

                if (due is null)
                {
                    if (target.Ticks > _now)
                    {
                        Volatile.Write(ref _now, target.Ticks);
                    }

                    return;
                }

                if (due.DueAt!.Value > _now)
                {
                    Volatile.Write(ref _now, due.DueAt.Value);
                }

                due.Rearm();
            }

            due.Fire();
        }
    }

    public void Advance(TimeSpan duration) => AdvanceTo(Elapsed + duration);

    private sealed class SimulatedTimer(SimulatedTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        private long _period;

        /// <summary>Gets the tick the timer next fires at, or <see langword="null"/> when it is stopped.</summary>
        public long? DueAt { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._lock)
            {
                if (dueTime == Timeout.InfiniteTimeSpan)
                {
                    DueAt = null;
                    owner._timers.Remove(this);
                    return true;
                }

                DueAt = owner._now + Math.Max(0, dueTime.Ticks);
                _period = period == Timeout.InfiniteTimeSpan ? 0 : Math.Max(0, period.Ticks);
                owner._timers.Add(this);
                return true;
            }
        }

        // Called under the owner's lock, just before the timer fires.
        public void Rearm()
        {
            if (_period > 0)
            {
                DueAt = owner._now + _period;
            }
            else
            {
                DueAt = null;
                owner._timers.Remove(this);
            }
        }

        public void Fire() => callback(state);

        public void Dispose()
        {
            lock (owner._lock)
            {
                DueAt = null;
                owner._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
