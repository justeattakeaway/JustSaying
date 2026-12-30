using JustSaying.Simulation.Tests.Harness;

namespace JustSaying.Simulation.Tests;

/// <summary>
/// Runs the subscriber pipeline in virtual time against backlogs that used to let messages wait out
/// their visibility timeout in JustSaying's buffers. A subscription group now only receives as many
/// messages as its handlers can start on soon, and renews the visibility of the ones it holds, so
/// each message should be handled once and never dead-lettered.
/// </summary>
[NotInParallel(nameof(SimulationRunner))]
public class SubscriberFlowTests
{
    [Test]
    public async Task A_Backlog_On_One_Queue_Is_Handled_Once_Each()
    {
        var result = await RunAsync(Scenarios.SingleQueueBacklog);

        ShouldBeClean(result);
        result.WaitMax.ShouldBeLessThan(Scenarios.SingleQueueBacklog.VisibilityTimeout);

        // 8 workers plus a receive batch, not the 120 the old fixed buffers held
        result.PeakBuffered.ShouldBeLessThanOrEqualTo(30);
    }

    [Test]
    public async Task A_Backlog_Across_Queues_Is_Handled_Once_Each()
    {
        var result = await RunAsync(Scenarios.MultiQueueBacklog);

        ShouldBeClean(result);
        result.WaitMax.ShouldBeLessThan(Scenarios.MultiQueueBacklog.VisibilityTimeout);
    }

    [Test]
    public async Task Scaled_Out_Consumers_Handle_Each_Message_Once()
    {
        var result = await RunAsync(Scenarios.ScaledOut);

        ShouldBeClean(result);
    }

    [Test]
    public async Task Long_Handlers_Do_Not_Strand_A_Receive_Batch()
    {
        var result = await RunAsync(Scenarios.LongHandlers);

        ShouldBeClean(result);
    }

    [Test]
    public async Task Handlers_That_Outlive_Their_Lease_Keep_It()
    {
        var result = await RunAsync(Scenarios.HandlerOutlivesLease);

        ShouldBeClean(result);
        result.LeasesLapsedDuringHandling.ShouldBe(0);
        result.ApiCalls.ShouldContainKey("ChangeMessageVisibilityBatch");
    }

    [Test]
    public async Task Mixed_Fast_And_Slow_Handlers_Are_Handled_Once_Each()
    {
        var result = await RunAsync(Scenarios.Bimodal);

        ShouldBeClean(result);
    }

    [Test]
    public async Task Fast_Handlers_Keep_Their_Throughput()
    {
        var result = await RunAsync(Scenarios.FastHandlers);

        ShouldBeClean(result);

        // 3,000 messages x 50ms over 8 workers is just under 19 seconds of handler time
        result.DrainTime.ShouldBeLessThan(TimeSpan.FromSeconds(20));
    }

    [Test]
    public async Task Without_Renewal_Handlers_That_Outlive_Their_Lease_Are_Redelivered()
    {
        var scenario = Scenarios.HandlerOutlivesLease with
        {
            Name = "handler outlives lease, renewal off",
            ConfigureGroup = g => g.WithVisibilityRenewal(false),
        };

        var result = await RunAsync(scenario);

        result.ApiCalls.ShouldNotContainKey("ChangeMessageVisibilityBatch");
        result.LeasesLapsedDuringHandling.ShouldBeGreaterThan(0);
        result.DeadLettered.ShouldBeGreaterThan(0);
    }

    [Test]
    public async Task Renewal_Stops_At_The_Maximum()
    {
        var scenario = Scenarios.HandlerOutlivesLease with
        {
            Name = "handler outlives lease, renewal capped",
            ConfigureGroup = g => g.WithMaxVisibilityRenewal(TimeSpan.FromSeconds(35)),
        };

        var result = await RunAsync(scenario);

        result.LeasesLapsedDuringHandling.ShouldBeGreaterThan(0);
        result.DuplicateInvocations.ShouldBeGreaterThan(0);
    }

    [Test]
    [Arguments(QueueAddressing.Named)]
    [Arguments(QueueAddressing.Arn)]
    [Arguments(QueueAddressing.ArnWithDeclaredVisibilityTimeout)]
    public async Task Handlers_Outliving_A_Short_Lease_Are_Handled_Once_However_The_Queue_Is_Addressed(QueueAddressing addressing)
    {
        // The reproduction from #2522: a 5 second visibility timeout and 8 second handlers. Before, a
        // queue addressed by ARN had no renewal, so each message was handled three times and then
        // dead-lettered anyway.
        var scenario = new Scenario
        {
            Name = $"short lease, addressed {addressing}",
            Addressing = addressing,
            MessagesPerQueue = 20,
            HandlerTime = TimeSpan.FromSeconds(8),
            VisibilityTimeout = TimeSpan.FromSeconds(5),
            MaxReceiveCount = 3,
        };

        var result = await RunAsync(scenario);

        ShouldBeClean(result);
        result.LeasesLapsedDuringHandling.ShouldBe(0);
        result.ApiCalls.ShouldContainKey("ChangeMessageVisibilityBatch");
    }

    private static void ShouldBeClean(SimulationResult result)
    {
        result.TimedOut.ShouldBeFalse();
        result.UniqueHandled.ShouldBe(result.Published);
        result.DuplicateInvocations.ShouldBe(0);
        result.StaleDeletes.ShouldBe(0);
        result.LeasesLapsedBeforeHandling.ShouldBe(0);
        result.DeadLettered.ShouldBe(0);
    }

    private static async Task<SimulationResult> RunAsync(Scenario scenario)
    {
        var result = await SimulationRunner.RunAsync(scenario);
        await TestContext.Current!.OutputWriter.WriteLineAsync(result.ToString());
        return result;
    }
}
