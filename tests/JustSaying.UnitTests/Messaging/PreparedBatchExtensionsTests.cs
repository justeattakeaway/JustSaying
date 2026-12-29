using JustSaying.Messaging;
using JustSaying.TestingFramework;

namespace JustSaying.UnitTests.Messaging;

public class PreparedBatchExtensionsTests
{
    private static PreparedBatch BatchTo(string destination) => new(destination, 1, _ => Task.CompletedTask);

    [Test]
    public async Task RequestsToTheSameDestinationAreSentOneAfterAnother()
    {
        PreparedBatch[] batches = [BatchTo("one"), BatchTo("one")];
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new List<PreparedBatch>();

        var sending = batches.SendAllAsync(batch =>
        {
            sent.Add(batch);
            return release.Task;
        });

        sent.ShouldBe([batches[0]]);

        release.SetResult();
        await sending;

        sent.ShouldBe(batches);
    }

    [Test]
    public async Task RequestsToDifferentDestinationsAreSentConcurrentlyUpToALimit()
    {
        var batches = Enumerable.Range(0, 15).Select(i => BatchTo($"topic-{i}")).ToList();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new List<PreparedBatch>();

        var sending = batches.SendAllAsync(batch =>
        {
            lock (sent)
            {
                sent.Add(batch);
            }

            return release.Task;
        });

        sent.Count.ShouldBe(10);

        release.SetResult();
        await sending;

        sent.ShouldBe(batches, ignoreOrder: true);
    }

    [Test]
    public async Task AFailedRequestStopsTheRestToThatDestination()
    {
        PreparedBatch[] batches = [BatchTo("one"), BatchTo("one"), BatchTo("two")];
        var sent = new List<PreparedBatch>();

        await Should.ThrowAsync<TestException>(() => batches.SendAllAsync(batch =>
        {
            sent.Add(batch);
            return batch == batches[0] ? Task.FromException(new TestException("Thrown by test")) : Task.CompletedTask;
        }));

        sent.ShouldBe([batches[0], batches[2]]);
    }
}
