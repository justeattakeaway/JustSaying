using System.Collections.Concurrent;
using Amazon.SQS;
using Amazon.SQS.Model;
using JustSaying.AwsTools.MessageHandling;
using JustSaying.AwsTools.MessageHandling.Dispatch;
using JustSaying.Messaging;
using JustSaying.Messaging.Channels.Receive;
using JustSaying.Messaging.Channels.SubscriptionGroups;
using JustSaying.Messaging.Compression;
using JustSaying.Messaging.Interrogation;
using JustSaying.Messaging.MessageSerialization;
using JustSaying.Messaging.Middleware;
using JustSaying.Messaging.Middleware.ErrorHandling;
using JustSaying.Messaging.Middleware.PostProcessing;
using JustSaying.Messaging.Monitoring;
using JustSaying.TestingFramework;
using Microsoft.Extensions.Logging.Abstractions;
using Message = Amazon.SQS.Model.Message;

namespace JustSaying.UnitTests.Messaging.Channels.SubscriptionGroupTests;

public class WhenDeletingAMessageFails
{
    [Test]
    public async Task SubsequentMessagesAreStillHandled()
    {
        // Arrange - a single subscriber, and the first DeleteMessage call fails transiently.
        const int messageCount = 3;
        var queue = new QueueWithFailingDelete("queue", messageCount, failingDeletes: 1);
        var handled = new ConcurrentDictionary<string, int>();
        var allHandled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Mirrors the order used by UseDefaults: the delete happens outside the error handler.
        var middleware = new SqsPostProcessorMiddleware();
        middleware.WithNext(new ErrorHandlerMiddleware(new NullOpMessageMonitor())
            .WithNext(new RecordingHandlerMiddleware(context =>
            {
                handled.AddOrUpdate(context.RawMessage.MessageId, 1, (_, count) => count + 1);
                if (handled.Count == messageCount)
                {
                    allHandled.TrySetResult();
                }
            })));

        var middlewareMap = new MiddlewareMap().Add<SimpleMessage>(queue.QueueName, middleware);
        var monitor = new NullOpMessageMonitor();
        var factory = new SubscriptionGroupFactory(
            new MessageDispatcher(monitor, middlewareMap, NullLoggerFactory.Instance),
            new MessageReceivePauseSignal(),
            monitor,
            NullLoggerFactory.Instance);

        var settings = new Dictionary<string, SubscriptionGroupConfigBuilder>
        {
            ["test"] = new SubscriptionGroupConfigBuilder("test").AddQueue(new SqsSource
            {
                SqsQueue = queue,
                MessageConverter = new InboundMessageConverter(
                    new FakeBodyDeserializer(new SimpleMessage()),
                    new MessageCompressionRegistry(),
                    isRawMessage: true),
            }),
        };

        var group = factory.Create(new SubscriptionGroupSettingsBuilder().WithDefaultConcurrencyLimit(1), settings);

        using var cts = new CancellationTokenSource();

        // Act
        var completion = group.RunAsync(cts.Token);
        await Task.WhenAny(allHandled.Task, completion, Task.Delay(TimeSpan.FromSeconds(10)));
        await cts.CancelAsync();
        await completion.HandleCancellation();

        // Assert
        handled.Count.ShouldBe(messageCount);
    }

    private sealed class RecordingHandlerMiddleware(Action<HandleMessageContext> onHandle) : MiddlewareBase<HandleMessageContext, bool>
    {
        protected override Task<bool> RunInnerAsync(HandleMessageContext context, Func<CancellationToken, Task<bool>> func, CancellationToken stoppingToken)
        {
            onHandle(context);
            return Task.FromResult(true);
        }
    }

    private sealed class FakeBodyDeserializer(JustSaying.Models.Message message) : IMessageBodySerializer
    {
        public string Serialize(object message) => throw new NotImplementedException();
        public object Deserialize(string body) => message;
    }

    private sealed class QueueWithFailingDelete(string queueName, int messageCount, int failingDeletes) : ISqsQueue
    {
        private readonly ConcurrentQueue<Message> _messages = new(
            Enumerable.Range(0, messageCount).Select(i => new Message
            {
                MessageId = $"message-{i}",
                ReceiptHandle = $"receipt-{i}",
                Body = "{}",
            }));

        private int _deletes;

        public string QueueName { get; } = queueName;
        public string RegionSystemName => "eu-west-1";
        public Uri Uri { get; } = new("http://localhost/queue");
        public string Arn => "arn:aws:sqs:eu-west-1:123456789012:queue";

        public InterrogationResult Interrogate() => InterrogationResult.Empty;

        public Task DeleteMessageAsync(string queueUrl, string receiptHandle, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _deletes) <= failingDeletes)
            {
                throw new AmazonSQSException("Simulated transient DeleteMessage failure");
            }

            return Task.CompletedTask;
        }

        public async Task<IList<Message>> ReceiveMessagesAsync(string queueUrl, int maxNumOfMessages, int secondsWaitTime, IList<string> attributesToLoad, CancellationToken cancellationToken)
        {
            var result = new List<Message>();
            while (result.Count < maxNumOfMessages && _messages.TryDequeue(out var message))
            {
                result.Add(message);
            }

            if (result.Count == 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
            }

            return result;
        }

        public Task TagQueueAsync(string queueUrl, Dictionary<string, string> tags, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ChangeMessageVisibilityAsync(string queueUrl, string receiptHandle, int visibilityTimeoutInSeconds, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<ChangeMessageVisibilityBatchResponse> ChangeMessageVisibilityBatchAsync(string queueUrl, List<ChangeMessageVisibilityBatchRequestEntry> entries, CancellationToken cancellationToken)
            => Task.FromResult(new ChangeMessageVisibilityBatchResponse
            {
                Successful = [.. entries.Select(entry => new ChangeMessageVisibilityBatchResultEntry { Id = entry.Id })],
                Failed = [],
            });
    }
}
