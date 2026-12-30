using JustSaying.Messaging;
using JustSaying.Messaging.Interrogation;
using JustSaying.Messaging.MessageSerialization;
using JustSaying.Messaging.Monitoring;
using JustSaying.Models;
using JustSaying.TestingFramework;
using Microsoft.Extensions.Logging.Abstractions;

namespace JustSaying.UnitTests.JustSayingBus;

public class WhenBatchPublishingWithABackoff
{
    [Test]
    public async Task TheBatchBackoffIsUsedBetweenAttempts()
    {
        // Arrange - the batch configuration has no backoff, but the single message configuration has a long one.
        var config = new MessagingConfig { PublishFailureReAttempts = 3, PublishFailureBackoff = TimeSpan.FromHours(1) };
        var batchConfig = new MessagingConfig { PublishFailureReAttempts = 3, PublishFailureBackoff = TimeSpan.Zero };

        var bus = new JustSaying.JustSayingBus(
            config,
            new NewtonsoftSerializationFactory(),
            null,
            NullLoggerFactory.Instance,
            new NullOpMessageMonitor(),
            batchConfig);

        var publisher = new FailsOncePublisher();
        bus.AddMessagePublisher<SimpleMessage>(publisher);
        bus.AddMessageBatchPublisher<SimpleMessage>(publisher);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        // Act - with the single message backoff this waits an hour and is cancelled.
        await bus.PublishBatchAsync([new SimpleMessage()], new PublishBatchMetadata(), cts.Token);

        // Assert
        publisher.Attempts.ShouldBe(2);
    }

    private sealed class FailsOncePublisher : IMessagePublisher, IMessageBatchPublisher
    {
        public int Attempts { get; private set; }

        public InterrogationResult Interrogate() => InterrogationResult.Empty;

        public Task StartAsync(CancellationToken stoppingToken) => Task.CompletedTask;

        public Task PublishAsync<TMessage>(TMessage message, CancellationToken cancellationToken) where TMessage : class
            => throw new NotSupportedException();

        public Task PublishAsync<TMessage>(TMessage message, PublishMetadata metadata, CancellationToken cancellationToken) where TMessage : class
            => throw new NotSupportedException();

        public Task PublishBatchAsync<TMessage>(IEnumerable<TMessage> messages, PublishBatchMetadata metadata, CancellationToken cancellationToken) where TMessage : class
        {
            if (++Attempts == 1)
            {
                throw new TestException("Simulated transient batch publish failure");
            }

            return Task.CompletedTask;
        }
    }
}
