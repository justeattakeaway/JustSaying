namespace JustSaying.Simulation.Tests.Harness;

/// <summary>
/// What happened in one simulation run. Times are virtual.
/// </summary>
public sealed record SimulationResult
{
    public required string Scenario { get; init; }

    public int Published { get; init; }

    public bool TimedOut { get; init; }

    /// <summary>Gets the virtual time from the backlog being seeded to every queue being empty.</summary>
    public TimeSpan DrainTime { get; init; }

    /// <summary>Gets how long the run took in real time.</summary>
    public TimeSpan WallTime { get; init; }

    public long DriverSteps { get; init; }

    public int UniqueHandled { get; init; }

    public int HandlerInvocations { get; init; }

    /// <summary>Gets the handler runs beyond the first for each message.</summary>
    public int DuplicateInvocations => HandlerInvocations - UniqueHandled;

    public int Receives { get; init; }

    /// <summary>Gets the receives beyond the first for each message.</summary>
    public int Redeliveries { get; init; }

    /// <summary>
    /// Gets the received copies whose lease lapsed before a handler started on them, including copies
    /// never handled at all.
    /// </summary>
    public int LeasesLapsedBeforeHandling { get; init; }

    /// <summary>Gets the copies whose lease lapsed while their handler was running.</summary>
    public int LeasesLapsedDuringHandling { get; init; }

    /// <summary>
    /// Gets the deletes made with a receipt handle SQS had already replaced. They succeed but delete
    /// nothing.
    /// </summary>
    public int StaleDeletes { get; init; }

    public int DeadLettered { get; init; }

    /// <summary>Gets the dead-lettered messages a handler had already completed successfully.</summary>
    public int DeadLetteredButHandled { get; init; }

    public int DeadLetteredNeverHandled { get; init; }

    /// <summary>Gets the 95th percentile of the time copies waited between receipt and handler start.</summary>
    public TimeSpan WaitP95 { get; init; }

    public TimeSpan WaitMax { get; init; }

    /// <summary>Gets the most copies received but not yet handed to a handler at any one time.</summary>
    public int PeakBuffered { get; init; }

    public IReadOnlyDictionary<string, int> ApiCalls { get; init; } = new Dictionary<string, int>();

    public override string ToString() =>
        $"{Scenario}: drain {DrainTime.TotalSeconds:0.0}s (wall {WallTime.TotalMilliseconds:0}ms, {DriverSteps} steps), " +
        $"handled {UniqueHandled}/{Published}, duplicates {DuplicateInvocations}, redeliveries {Redeliveries}, " +
        $"lapsed {LeasesLapsedBeforeHandling}+{LeasesLapsedDuringHandling}, stale deletes {StaleDeletes}, " +
        $"DLQ {DeadLettered} ({DeadLetteredButHandled} handled), wait p95 {WaitP95.TotalSeconds:0.0}s max {WaitMax.TotalSeconds:0.0}s, " +
        $"peak buffered {PeakBuffered}{(TimedOut ? ", TIMED OUT" : "")}";
}
