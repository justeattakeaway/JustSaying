namespace JustSaying.Simulation.Tests.Harness;

/// <summary>
/// Runs a simulation in virtual time: let in-flight work settle, then advance the clock to the next
/// timer (never more than <see cref="MaxStep"/> at once), and repeat.
/// </summary>
/// <remarks>
/// JustSaying awaits with <c>ConfigureAwait(false)</c>, so its continuations run on the thread pool
/// and cannot be forced onto one deterministic thread. Instead the driver waits until the pool looks
/// idle: no queued work items and no completed ones for a few consecutive checks. That makes runs
/// repeatable in outcome, but not necessarily identical event-for-event, so tests should assert
/// invariants and bounds rather than exact counts.
/// </remarks>
public sealed class VirtualTimeDriver(SimulatedTimeProvider clock)
{
    /// <summary>
    /// Gets or sets the largest single jump of the clock. Smaller steps limit the damage if the
    /// pool is misjudged as idle while work is still in flight, at the cost of more steps.
    /// </summary>
    public TimeSpan MaxStep { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Gets or sets how many consecutive idle checks count as settled.
    /// </summary>
    public int QuietChecks { get; init; } = 3;

    /// <summary>
    /// Gets or sets the real-time limit on settling at one instant before giving up and advancing
    /// anyway, so a busy-looping component cannot hang the run.
    /// </summary>
    public TimeSpan SettleTimeout { get; init; } = TimeSpan.FromSeconds(2);

    public long Steps { get; private set; }

    /// <summary>
    /// Advances virtual time until <paramref name="isDone"/> returns <see langword="true"/> or
    /// <paramref name="limit"/> of virtual time has passed.
    /// </summary>
    /// <returns><see langword="true"/> if <paramref name="isDone"/> was satisfied.</returns>
    public async Task<bool> RunUntilAsync(Func<bool> isDone, TimeSpan limit, CancellationToken cancellationToken = default)
    {
        var deadline = clock.Elapsed + limit;

        // Drive from a dedicated thread so the driver is not itself thread pool work.
        return await Task.Factory.StartNew(
            () =>
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Settle();

                    if (isDone())
                    {
                        return true;
                    }

                    if (clock.Elapsed >= deadline)
                    {
                        return false;
                    }

                    var now = clock.Elapsed;
                    var target = now + MaxStep;
                    if (clock.NextDue is { } next && next < target)
                    {
                        target = next < now ? now : next;
                    }

                    if (target > deadline)
                    {
                        target = deadline;
                    }

                    clock.AdvanceTo(target);
                    Steps++;
                }
            },
            cancellationToken,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).ConfigureAwait(false);
    }

    /// <summary>
    /// Advances virtual time by <paramref name="duration"/>, settling at every step.
    /// </summary>
    public Task AdvanceAsync(TimeSpan duration, CancellationToken cancellationToken = default)
        => RunUntilAsync(() => false, duration, cancellationToken);

    /// <summary>
    /// Blocks until the thread pool has had no queued and no completed work items for
    /// <see cref="QuietChecks"/> consecutive checks.
    /// </summary>
    public void Settle()
    {
        var started = Environment.TickCount64;
        var quiet = 0;
        long lastCompleted = ThreadPool.CompletedWorkItemCount;

        while (quiet < QuietChecks)
        {
            if (Environment.TickCount64 - started > SettleTimeout.TotalMilliseconds)
            {
                return;
            }

            Thread.SpinWait(200);
            Thread.Yield();

            long completed = ThreadPool.CompletedWorkItemCount;
            if (ThreadPool.PendingWorkItemCount == 0 && completed == lastCompleted)
            {
                quiet++;
            }
            else
            {
                quiet = 0;
                lastCompleted = completed;
            }
        }
    }
}
