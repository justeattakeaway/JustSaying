using System.Collections.Concurrent;
using JustSaying.Messaging;
using JustSaying.Messaging.Interrogation;
using JustSaying.Messaging.MessageSerialization;
using JustSaying.Messaging.Monitoring;
using JustSaying.Models;
using JustSaying.TestingFramework;
using Microsoft.Extensions.Logging.Abstractions;

namespace JustSaying.UnitTests.JustSayingBus;

public class WhenBatchPublishingFailsTransiently
{
    [Test]
    public async Task OnlyTheFailedChunkIsRetried()
    {
        // Arrange - 25 messages are sent in chunks of 10, 10 and 5; the second chunk fails once.
        var config = new MessagingConfig { PublishFailureReAttempts = 3, PublishFailureBackoff = TimeSpan.Zero };
        var bus = CreateBus(config);
        var publisher = new FlakyBatchPublisher(failingCalls: [2]);
        bus.AddMessagePublisher<SimpleMessage>(publisher);
        bus.AddMessageBatchPublisher<SimpleMessage>(publisher);

        var messages = Enumerable.Range(0, 25).Select(_ => new SimpleMessage { Id = Guid.NewGuid() }).ToList<Message>();

        // Act
        await bus.PublishBatchAsync(messages, new PublishBatchMetadata { BatchSize = 10 }, CancellationToken.None);

        // Assert
        publisher.AttemptedChunkSizes.ShouldBe([10, 10, 10, 5]);
        publisher.PublishCounts.Count.ShouldBe(messages.Count);
        publisher.PublishCounts.Values.ShouldAllBe(count => count == 1);
    }

    [Test]
    public async Task TheFailureIsThrownOnceAttemptsAreExhausted()
    {
        // Arrange - the second chunk always fails.
        var config = new MessagingConfig { PublishFailureReAttempts = 2, PublishFailureBackoff = TimeSpan.Zero };
        var bus = CreateBus(config);
        var publisher = new FlakyBatchPublisher(failingCalls: [2, 3]);
        bus.AddMessagePublisher<SimpleMessage>(publisher);
        bus.AddMessageBatchPublisher<SimpleMessage>(publisher);

        var messages = Enumerable.Range(0, 25).Select(_ => new SimpleMessage { Id = Guid.NewGuid() }).ToList<Message>();

        // Act and Assert
        await Should.ThrowAsync<TestException>(
            () => bus.PublishBatchAsync(messages, new PublishBatchMetadata { BatchSize = 10 }, CancellationToken.None));

        publisher.AttemptedChunkSizes.ShouldBe([10, 10, 10]);
        publisher.PublishCounts.Count.ShouldBe(10);
    }

    private static JustSaying.JustSayingBus CreateBus(MessagingConfig config)
        => new(
            config,
            new NewtonsoftSerializationFactory(),
            null,
            NullLoggerFactory.Instance,
            new NullOpMessageMonitor(),
            config);

    private sealed class FlakyBatchPublisher(int[] failingCalls) : IMessagePublisher, IMessageBatchPublisher
    {
        private int _calls;

        public List<int> AttemptedChunkSizes { get; } = [];
        public ConcurrentDictionary<Guid, int> PublishCounts { get; } = new();

        public InterrogationResult Interrogate() => InterrogationResult.Empty;

        public Task StartAsync(CancellationToken stoppingToken) => Task.CompletedTask;

        public Task PublishAsync<TMessage>(TMessage message, CancellationToken cancellationToken) where TMessage : class
            => throw new NotSupportedException();

        public Task PublishAsync<TMessage>(TMessage message, PublishMetadata metadata, CancellationToken cancellationToken) where TMessage : class
            => throw new NotSupportedException();

        public Task PublishBatchAsync<TMessage>(IEnumerable<TMessage> messages, PublishBatchMetadata metadata, CancellationToken cancellationToken) where TMessage : class
        {
            var batch = messages.Cast<Message>().ToList();
            AttemptedChunkSizes.Add(batch.Count);

            if (failingCalls.Contains(++_calls))
            {
                throw new TestException("Simulated transient batch publish failure");
            }

            foreach (var message in batch)
            {
                PublishCounts.AddOrUpdate(message.Id, 1, (_, count) => count + 1);
            }

            return Task.CompletedTask;
        }
    }
}
