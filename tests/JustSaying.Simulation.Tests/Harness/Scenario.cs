using JustSaying.Messaging.Channels.SubscriptionGroups;

namespace JustSaying.Simulation.Tests.Harness;

/// <summary>
/// One subscriber workload: a backlog seeded onto some queues, consumed by one or more buses whose
/// handlers each take <see cref="HandlerTime"/> of virtual time.
/// </summary>
public sealed record Scenario
{
    public required string Name { get; init; }

    public int Queues { get; init; } = 1;

    public int MessagesPerQueue { get; init; } = 100;

    /// <summary>Gets the number of bus instances consuming the same queues.</summary>
    public int Consumers { get; init; } = 1;

    public int ConcurrencyLimit { get; init; } = 8;

    public TimeSpan HandlerTime { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>Gets an optional per-message handler time, overriding <see cref="HandlerTime"/>.</summary>
    public Func<int, TimeSpan>? HandlerTimeForSeq { get; init; }

    public TimeSpan VisibilityTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Gets the number of receives after which SQS moves a message to the error queue.</summary>
    public int MaxReceiveCount { get; init; } = 5;

    /// <summary>Gets the simulated network round trip of every receive.</summary>
    public TimeSpan ReceiveLatency { get; init; } = TimeSpan.FromMilliseconds(20);

    /// <summary>Gets the virtual time after which the run is abandoned.</summary>
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Gets how the subscription addresses its queues: by name, so JustSaying creates them, or by ARN,
    /// so they are created beforehand with the same settings.
    /// </summary>
    public QueueAddressing Addressing { get; init; } = QueueAddressing.Named;

    /// <summary>Gets optional extra configuration for the subscription group, such as buffer sizes.</summary>
    public Action<SubscriptionGroupConfigBuilder>? ConfigureGroup { get; init; }

    public int Published => Queues * MessagesPerQueue;

    public TimeSpan HandlerTimeFor(int seq) => HandlerTimeForSeq?.Invoke(seq) ?? HandlerTime;

    public override string ToString() => Name;
}

public enum QueueAddressing
{
    /// <summary>Subscribed by name: JustSaying creates the queues.</summary>
    Named,

    /// <summary>Subscribed by ARN: JustSaying reads the visibility timeout from the queue on startup.</summary>
    Arn,

    /// <summary>Subscribed by ARN, declaring the visibility timeout so it isn't read.</summary>
    ArnWithDeclaredVisibilityTimeout,
}
