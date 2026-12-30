using JustSaying.Messaging.Channels.Flow;

namespace JustSaying.UnitTests.Messaging.Channels.Flow;

public class ReceiveCreditControllerTests
{
    private static readonly TimeSpan TargetWait = TimeSpan.FromSeconds(7.5);

    [Test]
    public void Before_Any_Handler_Completes_The_Target_Is_Concurrency_Plus_Prefetch()
    {
        var controller = new ReceiveCreditController(concurrency: 8, prefetch: 10, TargetWait);

        controller.Target.ShouldBe(18);
        controller.AverageHandlerTime.ShouldBeNull();
    }

    [Test]
    public async Task Slow_Handlers_Shrink_The_Headroom()
    {
        var controller = new ReceiveCreditController(concurrency: 8, prefetch: 10, TargetWait);
        await controller.AcquireAsync(1, CancellationToken.None);

        controller.Complete(TimeSpan.FromSeconds(20));

        // 8 workers clear 8 x 7.5 / 20 = 3 messages in the target wait
        controller.Target.ShouldBe(11);
    }

    [Test]
    public async Task Handlers_Slower_Than_The_Target_Wait_Get_No_Headroom()
    {
        var controller = new ReceiveCreditController(concurrency: 8, prefetch: 10, TargetWait);
        await controller.AcquireAsync(1, CancellationToken.None);

        controller.Complete(TimeSpan.FromMinutes(5));

        controller.Target.ShouldBe(8);
    }

    [Test]
    public async Task Fast_Handlers_Get_Headroom_Up_To_The_Maximum()
    {
        var controller = new ReceiveCreditController(concurrency: 8, prefetch: 10, TargetWait, maxHeadroom: 100);
        await controller.AcquireAsync(1, CancellationToken.None);

        controller.Complete(TimeSpan.FromMilliseconds(1));

        controller.Target.ShouldBe(108);
    }

    [Test]
    public async Task The_Average_Follows_Handler_Times_Gradually()
    {
        var controller = new ReceiveCreditController(concurrency: 1, prefetch: 1, TargetWait);
        await controller.AcquireAsync(1, CancellationToken.None);
        controller.Complete(TimeSpan.FromSeconds(10));

        await controller.AcquireAsync(1, CancellationToken.None);
        controller.Complete(TimeSpan.FromSeconds(20));

        controller.AverageHandlerTime.ShouldBe(TimeSpan.FromSeconds(11));
    }

    [Test]
    public async Task Messages_Done_With_Without_A_Handler_Do_Not_Change_The_Average()
    {
        var controller = new ReceiveCreditController(concurrency: 8, prefetch: 10, TargetWait);
        await controller.AcquireAsync(2, CancellationToken.None);

        controller.Complete(handlerTime: null);

        controller.AverageHandlerTime.ShouldBeNull();
        controller.Outstanding.ShouldBe(1);
    }

    [Test]
    public async Task Acquire_Reserves_No_More_Than_The_Room_Left()
    {
        var controller = new ReceiveCreditController(concurrency: 2, prefetch: 10, TargetWait);

        (await controller.AcquireAsync(10, CancellationToken.None)).ShouldBe(10);
        (await controller.AcquireAsync(10, CancellationToken.None)).ShouldBe(2);
        controller.Outstanding.ShouldBe(12);
    }

    [Test]
    public async Task Acquire_Waits_Until_A_Message_Is_Done_With()
    {
        var controller = new ReceiveCreditController(concurrency: 1, prefetch: 1, TargetWait);
        (await controller.AcquireAsync(10, CancellationToken.None)).ShouldBe(2);

        var waiting = controller.AcquireAsync(10, CancellationToken.None);
        await Task.Yield();
        waiting.IsCompleted.ShouldBeFalse();

        controller.Complete(handlerTime: null);

        (await waiting.WaitAsync(TimeSpan.FromSeconds(10))).ShouldBe(1);
    }

    [Test]
    public async Task Returned_Credits_Can_Be_Acquired_Again()
    {
        var controller = new ReceiveCreditController(concurrency: 1, prefetch: 1, TargetWait);
        (await controller.AcquireAsync(10, CancellationToken.None)).ShouldBe(2);

        var waiting = controller.AcquireAsync(10, CancellationToken.None);
        controller.Return(2);

        (await waiting.WaitAsync(TimeSpan.FromSeconds(10))).ShouldBe(2);
    }

    [Test]
    public async Task Acquire_Can_Be_Cancelled()
    {
        var controller = new ReceiveCreditController(concurrency: 1, prefetch: 1, TargetWait);
        await controller.AcquireAsync(10, CancellationToken.None);

        using var cts = new CancellationTokenSource();
        var waiting = controller.AcquireAsync(10, cts.Token);
        await cts.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Test]
    public async Task A_Rate_Limited_Group_Holds_What_The_Rate_Gets_Through_In_The_Target_Wait()
    {
        var controller = ReceiveCreditController.ForRate(messagesPerSecond: 4, prefetch: 10, TargetWait);

        controller.Target.ShouldBe(30);

        await controller.AcquireAsync(1, CancellationToken.None);
        controller.Complete(TimeSpan.FromSeconds(20));

        controller.Target.ShouldBe(30);
    }

    [Test]
    public void A_Rate_Limited_Group_Holds_At_Least_One_Receive_Batch()
    {
        var controller = ReceiveCreditController.ForRate(messagesPerSecond: 1, prefetch: 10, TargetWait);

        controller.Target.ShouldBe(10);
    }
}
