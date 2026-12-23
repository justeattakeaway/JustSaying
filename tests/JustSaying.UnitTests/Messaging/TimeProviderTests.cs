using Amazon.SQS.Model;
using JustSaying.Messaging;
using JustSaying.Messaging.Channels.Receive;
using JustSaying.Messaging.Channels.SubscriptionGroups;
using JustSaying.Messaging.Compression;
using JustSaying.Messaging.MessageHandling;
using JustSaying.Messaging.MessageSerialization;
using JustSaying.Messaging.Middleware;
using JustSaying.Messaging.Middleware.Logging;
using JustSaying.Messaging.Middleware.Receive;
using JustSaying.Messaging.Monitoring;
using JustSaying.TestingFramework;
using JustSaying.UnitTests.Messaging.Channels.Fakes;
using JustSaying.UnitTests.Messaging.Middleware;
using JustSaying.UnitTests.Messaging.Channels.SubscriptionGroupTests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace JustSaying.UnitTests.Messaging;

/// <summary>
/// Every wait, timeout and duration in JustSaying runs on an injected <see cref="TimeProvider"/>, so
/// tests can control time instead of sleeping. These tests check that each one follows the fake clock.
/// </summary>
public class TimeProviderTests
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(10);

    private static ILoggerFactory LoggerFactory => TestContext.Current!.OutputWriter.ToLoggerFactory();

    [Test]
    public async Task Publish_Retry_Waits_For_The_Back_Off_On_The_Bus_Clock()
    {
        var time = new FakeTimeProvider();
        var config = Substitute.For<IMessagingConfig>();
        config.PublishFailureReAttempts.Returns(2);
        config.PublishFailureBackoff.Returns(TimeSpan.FromSeconds(10));

        var attempts = 0;
        var publisher = Substitute.For<IMessagePublisher>();
        publisher.PublishAsync(Arg.Any<SimpleMessage>(), Arg.Any<PublishMetadata>(), Arg.Any<CancellationToken>())
            .Returns(_ => Interlocked.Increment(ref attempts) == 1
                ? Task.FromException(new TestException("First attempt fails"))
                : Task.CompletedTask);

        var bus = new JustSaying.JustSayingBus(
            config,
            new NewtonsoftSerializationFactory(),
            LoggerFactory,
            new NullOpMessageMonitor())
        {
            TimeProvider = time,
        };
        bus.AddMessagePublisher<SimpleMessage>(publisher);
        await bus.StartAsync(CancellationToken.None);

        var publish = bus.PublishAsync(new SimpleMessage(), CancellationToken.None);

        // The first attempt fails at once and the retry waits for the back-off
        Volatile.Read(ref attempts).ShouldBe(1);

        time.Advance(TimeSpan.FromSeconds(10) - TimeSpan.FromMilliseconds(1));
        publish.IsCompleted.ShouldBeFalse();
        Volatile.Read(ref attempts).ShouldBe(1);

        time.Advance(TimeSpan.FromMilliseconds(1));
        await publish.WaitAsync(Watchdog);
        Volatile.Read(ref attempts).ShouldBe(2);
    }

    [Test]
    public async Task Receive_Is_Abandoned_After_The_Read_Timeout_On_The_Buffer_Clock()
    {
        var time = new FakeTimeProvider();
        var readTimeout = TimeSpan.FromMinutes(5);

        var receiveCalls = 0;
        var firstReceiveCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondReceiveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // A receive that never returns on its own, like a hung connection
        var queue = new FakeSqsQueue(async ct =>
        {
            if (Interlocked.Increment(ref receiveCalls) > 1)
            {
                secondReceiveStarted.TrySetResult();
            }

            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                firstReceiveCancelled.TrySetResult();
                throw;
            }

            return [];
        });

        var buffer = new MessageReceiveBuffer(
            10,
            10,
            readTimeout,
            TimeSpan.FromSeconds(20),
            new SqsSource
            {
                SqsQueue = queue,
                MessageConverter = new InboundMessageConverter(SimpleMessage.Serializer.Erase(), new MessageCompressionRegistry(), false),
            },
            new DefaultReceiveMessagesMiddleware(LoggerFactory.CreateLogger<DefaultReceiveMessagesMiddleware>()),
            null,
            new NullOpMessageMonitor(),
            LoggerFactory.CreateLogger<IMessageReceiveBuffer>(),
            time);

        using var cts = new CancellationTokenSource();
        var running = buffer.RunAsync(cts.Token);

        await WaitUntilAsync(() => Volatile.Read(ref receiveCalls) == 1);

        time.Advance(readTimeout - TimeSpan.FromMilliseconds(1));
        firstReceiveCancelled.Task.IsCompleted.ShouldBeFalse();

        time.Advance(TimeSpan.FromMilliseconds(1));
        await firstReceiveCancelled.Task.WaitAsync(Watchdog);

        // The buffer carries on and polls again
        await secondReceiveStarted.Task.WaitAsync(Watchdog);

        await cts.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => running.WaitAsync(Watchdog));
    }

    [Test]
    public async Task Handler_Execution_Time_Is_Measured_On_The_Bus_Clock()
    {
        var time = new FakeTimeProvider();
        var handlerDuration = TimeSpan.FromSeconds(3);

        var handler = new InspectableHandler<OrderAccepted>
        {
            OnHandle = _ => time.Advance(handlerDuration),
        };

        var monitor = new TrackingLoggingMonitor(LoggerFactory.CreateLogger<TrackingLoggingMonitor>());
        var serviceResolver = new InMemoryServiceResolver(c =>
            c.AddSingleton<IHandlerAsync<OrderAccepted>>(handler)
                .AddSingleton<IMessageMonitor>(monitor)
                .AddSingleton(LoggerFactory));

        var middleware = new HandlerMiddlewareBuilder(
                serviceResolver,
                serviceResolver,
                typeof(OrderAccepted),
                messageMetadataProvider: null,
                time)
            .Use(new LoggingMiddleware(LoggerFactory))
            .UseStopwatch(handler.GetType())
            .UseHandler<OrderAccepted>()
            .Build();

        var result = await middleware.RunAsync(TestHandleContexts.From<OrderAccepted>(), null, CancellationToken.None);

        result.ShouldBeTrue();
        monitor.HandlerExecutionTimes.ShouldHaveSingleItem().duration.ShouldBe(handlerDuration);
        monitor.HandledTimes.ShouldHaveSingleItem().ShouldBe(handlerDuration);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var cts = new CancellationTokenSource(Watchdog);
        while (!condition())
        {
            await Task.Delay(1, cts.Token);
        }
    }
}
