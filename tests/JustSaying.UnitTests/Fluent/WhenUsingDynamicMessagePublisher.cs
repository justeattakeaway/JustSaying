using JustSaying.Fluent;
using JustSaying.Messaging;
using JustSaying.Messaging.Interrogation;
using JustSaying.Models;
using JustSaying.TestingFramework;
using Microsoft.Extensions.Logging.Abstractions;

namespace JustSaying.UnitTests.Fluent;

public class WhenUsingDynamicMessagePublisher
{
    [Test]
    public async Task ACancelledFirstPublishDoesNotBreakLaterPublishes()
    {
        // Arrange - topic initialization takes a while, and the first caller gives up.
        var publisher = new CountingPublisher();
        var startupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStartup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sut = CreatePublisher(publisher, async _ =>
        {
            startupStarted.TrySetResult();
            await releaseStartup.Task;
        });

        using var cts = new CancellationTokenSource();
        var first = sut.PublishAsync(new SimpleMessage(), cts.Token);
        await startupStarted.Task;
        await cts.CancelAsync();

        // Act and Assert
        await Should.ThrowAsync<OperationCanceledException>(() => first.WaitAsync(TimeSpan.FromSeconds(5)));

        releaseStartup.SetResult();
        await sut.PublishAsync(new SimpleMessage(), CancellationToken.None);

        publisher.Published.ShouldBe(1);
    }

    [Test]
    public async Task AFailedTopicInitializationIsRetriedOnTheNextPublish()
    {
        // Arrange - the first topic initialization fails, e.g. because it was throttled.
        var publisher = new CountingPublisher();
        int startups = 0;
        var sut = CreatePublisher(publisher, _ =>
            Interlocked.Increment(ref startups) == 1
                ? Task.FromException(new TestException("Simulated throttling"))
                : Task.CompletedTask);

        // Act
        await Should.ThrowAsync<TestException>(() => sut.PublishAsync(new SimpleMessage(), CancellationToken.None));
        await sut.PublishAsync(new SimpleMessage(), CancellationToken.None);

        // Assert
        startups.ShouldBe(2);
        publisher.Published.ShouldBe(1);
    }

    [Test]
    public async Task TopicInitializationRunsOnceForConcurrentPublishes()
    {
        // Arrange
        var publisher = new CountingPublisher();
        int startups = 0;
        var releaseStartup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sut = CreatePublisher(publisher, async _ =>
        {
            Interlocked.Increment(ref startups);
            await releaseStartup.Task;
        });

        // Act
        var publishes = Enumerable.Range(0, 3).Select(_ => sut.PublishAsync(new SimpleMessage(), CancellationToken.None)).ToList();
        releaseStartup.SetResult();
        await Task.WhenAll(publishes);

        // Assert
        startups.ShouldBe(1);
        publisher.Published.ShouldBe(3);
    }

    private static DynamicMessagePublisher CreatePublisher(CountingPublisher publisher, Func<CancellationToken, Task> startupTask)
        => new(
            _ => "topic",
            _ => new StaticPublicationConfiguration(startupTask, publisher, publisher),
            NullLoggerFactory.Instance);

    private sealed class CountingPublisher : IMessagePublisher, IMessageBatchPublisher
    {
        private int _published;

        public int Published => _published;

        public InterrogationResult Interrogate() => InterrogationResult.Empty;

        public Task StartAsync(CancellationToken stoppingToken) => Task.CompletedTask;

        public Task PublishAsync<TMessage>(TMessage message, CancellationToken cancellationToken) where TMessage : class
            => PublishAsync(message, null, cancellationToken);

        public Task PublishAsync<TMessage>(TMessage message, PublishMetadata metadata, CancellationToken cancellationToken) where TMessage : class
        {
            Interlocked.Increment(ref _published);
            return Task.CompletedTask;
        }

        public Task PublishBatchAsync<TMessage>(IEnumerable<TMessage> messages, PublishBatchMetadata metadata, CancellationToken cancellationToken) where TMessage : class
        {
            Interlocked.Add(ref _published, messages.Count());
            return Task.CompletedTask;
        }
    }
}
