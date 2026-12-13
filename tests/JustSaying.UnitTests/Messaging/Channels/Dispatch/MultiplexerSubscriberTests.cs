using System.Runtime.CompilerServices;
using JustSaying.AwsTools.MessageHandling.Dispatch;
using JustSaying.Messaging.Channels.Context;
using JustSaying.Messaging.Channels.Dispatch;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace JustSaying.UnitTests.Messaging.Channels.Dispatch;

public class MultiplexerSubscriberTests
{
    [Test]
    public async Task KeepsDispatchingAfterADispatchThrows()
    {
        var messages = Enumerable.Range(0, 3).Select(_ => Substitute.For<IQueueMessageContext>()).ToList();
        var dispatched = new List<IQueueMessageContext>();
        var dispatcher = Substitute.For<IMessageDispatcher>();
        dispatcher.DispatchMessageAsync(Arg.Any<IQueueMessageContext>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var message = call.Arg<IQueueMessageContext>();
                dispatched.Add(message);
                return message == messages[0]
                    ? Task.FromException(new InvalidOperationException("Simulated failure, e.g. DeleteMessage threw"))
                    : Task.CompletedTask;
            });

        var subscriber = new MultiplexerSubscriber(dispatcher, "test-subscriber", NullLogger<MultiplexerSubscriber>.Instance);
        subscriber.Subscribe(ToAsyncEnumerable(messages));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await subscriber.RunAsync(cts.Token);

        dispatched.ShouldBe(messages);
    }

    [Test]
    public async Task StopsWhenCancelled()
    {
        var dispatcher = Substitute.For<IMessageDispatcher>();
        dispatcher.DispatchMessageAsync(Arg.Any<IQueueMessageContext>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>()));

        var subscriber = new MultiplexerSubscriber(dispatcher, "test-subscriber", NullLogger<MultiplexerSubscriber>.Instance);
        subscriber.Subscribe(ToAsyncEnumerable([Substitute.For<IQueueMessageContext>()]));

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Should.ThrowAsync<OperationCanceledException>(() => subscriber.RunAsync(cts.Token));
    }

    private static async IAsyncEnumerable<IQueueMessageContext> ToAsyncEnumerable(
        IEnumerable<IQueueMessageContext> messages,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var message in messages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return message;
        }
    }
}
