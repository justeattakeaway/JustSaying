using JustSaying.Simulation.Tests.Harness;

namespace JustSaying.Simulation.Tests;

/// <summary>
/// Characterises how the subscriber pipeline behaves today, in virtual time. With the default buffer
/// sizes a subscription group holds 100 + 20 messages per queue ahead of its workers, and under a
/// backlog those messages can wait out their visibility timeout before a handler sees them. SQS then
/// redelivers them: the stale copy is still handled, its delete silently does nothing, the fresh
/// copy is handled again, and every receive counts towards the error queue.
/// </summary>
/// <remarks>
/// These tests pin down the current behaviour so the fixes that follow can flip them. They assert
/// that the problem appears and roughly how badly, not exact counts, as the runs are repeatable in
/// outcome but not event-for-event.
/// </remarks>
[NotInParallel(nameof(SimulationRunner))]
public class BufferedLeaseExpiryTests
{
    [Test]
    public async Task Default_Buffers_Let_Leases_Lapse_Under_A_Backlog()
    {
        var result = await RunAsync(Scenarios.SingleQueueBacklog);

        result.TimedOut.ShouldBeFalse();
        result.UniqueHandled.ShouldBe(result.Published);

        // Messages wait longer than their 30 second lease before a handler starts on them...
        result.PeakBuffered.ShouldBeGreaterThanOrEqualTo(100);
        result.WaitMax.ShouldBeGreaterThan(Scenarios.SingleQueueBacklog.VisibilityTimeout);
        result.LeasesLapsedBeforeHandling.ShouldBeGreaterThan(50);

        // ...so they are handled more than once, their deletes do nothing, and handled messages are
        // dead-lettered.
        result.DuplicateInvocations.ShouldBeGreaterThan(50);
        result.StaleDeletes.ShouldBeGreaterThan(50);
        result.DeadLetteredButHandled.ShouldBeGreaterThan(0);
    }

    [Test]
    public async Task Default_Buffers_Are_Worse_With_More_Queues_In_A_Group()
    {
        var result = await RunAsync(Scenarios.MultiQueueBacklog);

        result.TimedOut.ShouldBeFalse();
        result.UniqueHandled.ShouldBe(result.Published);
        result.PeakBuffered.ShouldBeGreaterThanOrEqualTo(150);
        result.DuplicateInvocations.ShouldBeGreaterThan(50);
        result.DeadLetteredButHandled.ShouldBeGreaterThan(0);
    }

    [Test]
    public async Task Scaled_Out_Consumers_Still_Handle_Messages_Twice()
    {
        var result = await RunAsync(Scenarios.ScaledOut);

        result.TimedOut.ShouldBeFalse();
        result.UniqueHandled.ShouldBe(result.Published);
        result.DuplicateInvocations.ShouldBeGreaterThan(50);
        result.StaleDeletes.ShouldBeGreaterThan(50);
    }

    [Test]
    public async Task Long_Handlers_Let_Even_One_Receive_Batch_Lapse()
    {
        var result = await RunAsync(Scenarios.LongHandlers);

        result.TimedOut.ShouldBeFalse();
        result.UniqueHandled.ShouldBe(result.Published);
        result.DuplicateInvocations.ShouldBeGreaterThan(50);
        result.DeadLetteredButHandled.ShouldBeGreaterThan(0);
    }

    [Test]
    public async Task Minimal_Buffers_Avoid_Lapses_Under_The_Same_Backlog()
    {
        var scenario = Scenarios.SingleQueueBacklog with
        {
            Name = "single-queue backlog, minimal buffers",
            ConfigureGroup = g => g.WithMultiplexerCapacity(1).WithBufferSize(1),
        };

        var result = await RunAsync(scenario);

        result.TimedOut.ShouldBeFalse();
        result.UniqueHandled.ShouldBe(result.Published);
        result.DuplicateInvocations.ShouldBe(0);
        result.StaleDeletes.ShouldBe(0);
        result.DeadLettered.ShouldBe(0);
        result.WaitMax.ShouldBeLessThan(scenario.VisibilityTimeout);
    }

    [Test]
    public async Task Fast_Handlers_Drain_Without_Problems()
    {
        var result = await RunAsync(Scenarios.FastHandlers);

        result.TimedOut.ShouldBeFalse();
        result.UniqueHandled.ShouldBe(result.Published);
        result.DuplicateInvocations.ShouldBe(0);
        result.DeadLettered.ShouldBe(0);

        // 3,000 messages x 50ms over 8 workers is just under 19 seconds of handler time
        result.DrainTime.ShouldBeLessThan(TimeSpan.FromSeconds(25));
    }

    [Test]
    public async Task Handlers_That_Outlive_Their_Lease_Are_Redelivered()
    {
        var result = await RunAsync(Scenarios.HandlerOutlivesLease);

        result.LeasesLapsedDuringHandling.ShouldBeGreaterThan(0);
        result.DeadLettered.ShouldBeGreaterThan(0);
    }

    private static async Task<SimulationResult> RunAsync(Scenario scenario)
    {
        var result = await SimulationRunner.RunAsync(scenario);
        await TestContext.Current!.OutputWriter.WriteLineAsync(result.ToString());
        return result;
    }
}
