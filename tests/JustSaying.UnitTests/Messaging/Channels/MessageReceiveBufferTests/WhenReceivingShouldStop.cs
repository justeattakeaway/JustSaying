using Amazon.SQS.Model;
using JustSaying.Messaging;
using JustSaying.Messaging.Channels.Receive;
using JustSaying.Messaging.Channels.SubscriptionGroups;
using JustSaying.Messaging.Compression;
using JustSaying.Messaging.MessageSerialization;
using JustSaying.Messaging.Middleware;
using JustSaying.Messaging.Middleware.Receive;
using JustSaying.TestingFramework;
using JustSaying.UnitTests.Messaging.Channels.SubscriptionGroupTests;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace JustSaying.UnitTests.Messaging.Channels.MessageReceiveBufferTests;

public class WhenReceivingShouldStop
{
    private class TestMessage : Message { }

    private MessageReceivePauseSignal _messageReceivePauseSignal;
    private MessageReceiveBuffer _messageReceiveBuffer;
    private FakeSqsQueue _queue;
    private FakeTimeProvider _time;

    [Before(Test)]
    public void Setup()
    {
        var loggerFactory = TestContext.Current!.OutputWriter.ToLoggerFactory();

        MiddlewareBase<ReceiveMessagesContext, IList<Message>> sqsMiddleware =
            new DelegateMiddleware<ReceiveMessagesContext, IList<Message>>();

        var messages = new List<Message> { new TestMessage() };
        _queue = new FakeSqsQueue(ct => Task.FromResult(messages.AsEnumerable()))
        {
            MaxNumberOfMessagesToReceive = 10
        };

        var source = new SqsSource
        {
            SqsQueue = _queue,
            MessageConverter = new InboundMessageConverter(SimpleMessage.Serializer.Erase(), new MessageCompressionRegistry(), false)
        };

        _messageReceivePauseSignal = new MessageReceivePauseSignal();
        _time = new FakeTimeProvider();

        var monitor = new TrackingLoggingMonitor(
            loggerFactory.CreateLogger<TrackingLoggingMonitor>());

        _messageReceiveBuffer = new MessageReceiveBuffer(
            10,
            10,
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(1),
            source,
            sqsMiddleware,
            _messageReceivePauseSignal,
            monitor,
            loggerFactory.CreateLogger<IMessageReceiveBuffer>(),
            _time);
    }

    private async Task<int> Messages()
    {
        int messagesProcessed = 0;

        while (true)
        {
            var couldRead = await _messageReceiveBuffer.Reader.WaitToReadAsync();
            if (!couldRead) break;

            while (_messageReceiveBuffer.Reader.TryRead(out _))
            {
                messagesProcessed++;
            }
        }

        return messagesProcessed;
    }

    private async Task AdvanceAsync(TimeSpan duration)
    {
        var step = TimeSpan.FromMilliseconds(100);
        for (var elapsed = TimeSpan.Zero; elapsed < duration; elapsed += step)
        {
            _time.Advance(step);
            await Task.Yield();
        }
    }

    [Test]
    public async Task No_Messages_Are_Processed()
    {
        // Signal stop receiving messages
        _messageReceivePauseSignal.Pause();

        using var cts = new CancellationTokenSource();
        _ = _messageReceiveBuffer.RunAsync(cts.Token);
        var readTask = Messages();

        // Let a minute of paused time pass: the buffer wakes every 100ms to check the signal
        await AdvanceAsync(TimeSpan.FromMinutes(1));
        _queue.ReceiveMessageRequests.ShouldBeEmpty();

        // Cancel token
        await cts.CancelAsync();

        // Ensure buffer completes
        await _messageReceiveBuffer.Reader.Completion;

        // Get the number of messages we read
        var messagesRead = await readTask;

        // Make sure that number makes sense
        messagesRead.ShouldBe(0);
    }

    [Test]
    public async Task All_Messages_Are_Processed_After_Starting()
    {
        // Signal stop receiving messages
        _messageReceivePauseSignal.Pause();

        using var cts = new CancellationTokenSource();
        _ = _messageReceiveBuffer.RunAsync(cts.Token);
        var readTask = Messages();

        // Let paused time pass without receiving anything
        await AdvanceAsync(TimeSpan.FromSeconds(10));
        _queue.ReceiveMessageRequests.ShouldBeEmpty();

        // Signal start receiving messages; the buffer notices on its next 100ms wake-up
        _messageReceivePauseSignal.Resume();

        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!_queue.ReceivedAllMessages.IsCompleted)
        {
            watchdog.Token.ThrowIfCancellationRequested();
            await AdvanceAsync(TimeSpan.FromMilliseconds(100));
        }

        // Cancel token
        await cts.CancelAsync();

        // Ensure buffer completes
        await _messageReceiveBuffer.Reader.Completion;

        // Get the number of messages we read
        var messagesRead = await readTask;

        // Make sure that number makes sense
        messagesRead.ShouldBeGreaterThan(0);
        messagesRead.ShouldBeLessThanOrEqualTo(10);
    }
}
