using JustSaying.Simulation.Tests.Harness;

namespace JustSaying.Simulation.Tests;

/// <summary>
/// The workloads from the backpressure research, at real visibility timeouts rather than scaled down.
/// All use the default visibility timeout of 30 seconds and the default subscription group settings
/// unless stated.
/// </summary>
public static class Scenarios
{
    /// <summary>
    /// A 400-message backlog on one queue, 8 workers and 3 second handlers. The defaults hold 120
    /// messages ahead of the workers, so each waits about 45 seconds: longer than its lease.
    /// </summary>
    public static Scenario SingleQueueBacklog { get; } = new()
    {
        Name = "single-queue backlog",
        MessagesPerQueue = 400,
        HandlerTime = TimeSpan.FromSeconds(3),
    };

    /// <summary>
    /// The same 3 second handlers, but a 120-message backlog over five queues in one group (600 in
    /// all). Each queue adds 20 held messages, so the problem starts at shorter handler times.
    /// </summary>
    public static Scenario MultiQueueBacklog { get; } = new()
    {
        Name = "multi-queue backlog",
        Queues = 5,
        MessagesPerQueue = 120,
        HandlerTime = TimeSpan.FromSeconds(2),
    };

    /// <summary>
    /// 100 messages with 20 second handlers: even a single receive batch of 10 outlives its lease
    /// while it waits for the 8 workers.
    /// </summary>
    public static Scenario LongHandlers { get; } = new()
    {
        Name = "long handlers",
        MessagesPerQueue = 100,
        HandlerTime = TimeSpan.FromSeconds(20),
        TimeLimit = TimeSpan.FromHours(1),
    };

    /// <summary>
    /// Handlers that take longer than the visibility timeout: only renewing the lease can help.
    /// </summary>
    public static Scenario HandlerOutlivesLease { get; } = new()
    {
        Name = "handler outlives lease",
        MessagesPerQueue = 24,
        HandlerTime = TimeSpan.FromSeconds(45),
        TimeLimit = TimeSpan.FromHours(1),
    };

    /// <summary>
    /// 3,000 fast messages (50ms handlers): the throughput baseline that any fix must not slow down.
    /// </summary>
    public static Scenario FastHandlers { get; } = new()
    {
        Name = "fast handlers",
        MessagesPerQueue = 3_000,
        HandlerTime = TimeSpan.FromMilliseconds(50),
    };

    /// <summary>
    /// The single-queue backlog shared by three consumers, as when a service scales out.
    /// </summary>
    public static Scenario ScaledOut { get; } = SingleQueueBacklog with
    {
        Name = "scaled out (3 consumers)",
        MessagesPerQueue = 1_200,
        Consumers = 3,
    };

    /// <summary>
    /// 1,000 messages where most handlers take 100ms but every tenth takes 40 seconds, longer than the
    /// lease: the average handler time hides the slow ones, so they need renewal while fast ones
    /// keep the workers busy.
    /// </summary>
    public static Scenario Bimodal { get; } = new()
    {
        Name = "bimodal handlers",
        MessagesPerQueue = 1_000,
        HandlerTimeForSeq = seq => seq % 10 == 0 ? TimeSpan.FromSeconds(40) : TimeSpan.FromMilliseconds(100),
        TimeLimit = TimeSpan.FromHours(1),
    };
}
