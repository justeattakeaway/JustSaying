using Amazon.SQS.Model;
using JustSaying.AwsTools.MessageHandling.Dispatch;
using JustSaying.Messaging;
using JustSaying.Messaging.Channels.Context;
using JustSaying.Messaging.Channels.Dispatch;
using Microsoft.Extensions.Logging.Abstractions;

namespace JustSaying.UnitTests.Messaging.Channels.Dispatch;

public class MultiplexerSubscriberTests
{
    [Test]
    public async Task Exception_From_Dispatcher_Does_Not_Stop_Subscriber()
    {
        // Arrange
        var dispatcher = new ThrowingDispatcher();
        var subscriber = new MultiplexerSubscriber(
            dispatcher,
            "subscriber",
            NullLogger<MultiplexerSubscriber>.Instance);

        subscriber.Subscribe(GetMessagesAsync(3));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        // Act
        await subscriber.RunAsync(cts.Token);

        // Assert
        dispatcher.Calls.ShouldBe(3);
    }

    [Test]
    public async Task Cancellation_From_Dispatcher_Stops_Subscriber()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        var dispatcher = new ThrowingDispatcher(cts);
        var subscriber = new MultiplexerSubscriber(
            dispatcher,
            "subscriber",
            NullLogger<MultiplexerSubscriber>.Instance);

        subscriber.Subscribe(GetMessagesAsync(3));

        // Act and Assert
        await Should.ThrowAsync<OperationCanceledException>(() => subscriber.RunAsync(cts.Token));
        dispatcher.Calls.ShouldBe(1);
    }

    private static async IAsyncEnumerable<IQueueMessageContext> GetMessagesAsync(int count)
    {
        for (int i = 0; i < count; i++)
        {
            yield return new StubMessageContext(new Message { MessageId = i.ToString() });
        }

        await Task.CompletedTask;
    }

    private sealed class ThrowingDispatcher(CancellationTokenSource cancelOnDispatch = null) : IMessageDispatcher
    {
        public int Calls { get; private set; }

        public Task DispatchMessageAsync(IQueueMessageContext messageContext, CancellationToken cancellationToken)
        {
            Calls++;

            if (cancelOnDispatch is not null)
            {
                cancelOnDispatch.Cancel();
                throw new OperationCanceledException(cancellationToken);
            }

            throw new InvalidOperationException("Middleware failure");
        }
    }

    private sealed class StubMessageContext(Message message) : IQueueMessageContext
    {
        public Message Message { get; } = message;
        public Uri QueueUri => null;
        public string QueueName => "queue";
        public IInboundMessageConverter MessageConverter => null;

        public Task UpdateMessageVisibilityTimeout(TimeSpan visibilityTimeout, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task DeleteMessage(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
