using JustSaying.Messaging;
using JustSaying.Messaging.Interrogation;
using JustSaying.Messaging.MessageSerialization;
using JustSaying.Messaging.Monitoring;
using JustSaying.Models;
using JustSaying.TestingFramework;
using Microsoft.Extensions.Logging.Abstractions;

namespace JustSaying.UnitTests.JustSayingBus;

public class WhenBatchPublishingWithOnlyABatchPublisher
{
    [Test]
    public async Task TheBatchIsPublished()
    {
        // Arrange - the publisher implements IMessageBatchPublisher but not IMessagePublisher.
        var config = new MessagingConfig();
        var bus = new JustSaying.JustSayingBus(
            config,
            new NewtonsoftSerializationFactory(),
            null,
            NullLoggerFactory.Instance,
            new NullOpMessageMonitor(),
            config);

        var publisher = new BatchOnlyPublisher();
        bus.AddMessageBatchPublisher<SimpleMessage>(publisher);

        // Act
        await bus.PublishBatchAsync([new SimpleMessage(), new SimpleMessage()], new PublishBatchMetadata(), CancellationToken.None);

        // Assert
        publisher.PublishedCount.ShouldBe(2);
    }

    private sealed class BatchOnlyPublisher : IMessageBatchPublisher
    {
        public int PublishedCount { get; private set; }

        public InterrogationResult Interrogate() => InterrogationResult.Empty;

        public Task StartAsync(CancellationToken stoppingToken) => Task.CompletedTask;

        public Task PublishBatchAsync<TMessage>(IEnumerable<TMessage> messages, PublishBatchMetadata metadata, CancellationToken cancellationToken) where TMessage : class
        {
            PublishedCount += messages.Count();
            return Task.CompletedTask;
        }
    }
}
