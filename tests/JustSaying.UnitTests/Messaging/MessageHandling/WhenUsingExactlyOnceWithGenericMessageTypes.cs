using Amazon.SQS.Model;
using JustSaying.Messaging.MessageHandling;
using JustSaying.Messaging.Middleware;
using JustSaying.TestingFramework;
using JustSaying.UnitTests.Messaging.Channels.Fakes;
using JustSaying.UnitTests.Messaging.Channels.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace JustSaying.UnitTests.Messaging.MessageHandling;

/// <summary>
/// Exactly-once errors and logs spell a generic message type as C# does (<c>Envelope&lt;Order&gt;</c>),
/// not with the CLR's <c>Envelope`1</c>.
/// </summary>
public class WhenUsingExactlyOnceWithGenericMessageTypes
{
    private TextWriter OutputHelper => TestContext.Current!.OutputWriter;

    public sealed class Order
    {
        public string OrderRef { get; set; }
    }

    public sealed class Envelope<T>
    {
        public T Data { get; set; }
    }

    private static readonly string EnvelopeOfOrder =
        $"{typeof(WhenUsingExactlyOnceWithGenericMessageTypes).FullName}+Envelope<{typeof(Order).FullName}>";

    [Test]
    public void TheMissingKeySelectorErrorNamesTheTypeReadably()
    {
        var builder = new HandlerMiddlewareBuilder(CreateResolver(), CreateResolver());

        var exception = Should.Throw<InvalidOperationException>(
            () => builder.UseExactlyOnce<Envelope<Order>>("envelope-lock"));

        exception.Message.ShouldContain($"'{EnvelopeOfOrder}'");
        exception.Message.ShouldContain("UseExactlyOnce<Envelope<Order>>(\"envelope-lock\", deduplicationKeySelector");
        exception.Message.ShouldNotContain("`1");
    }

    [Test]
    public void TheMessageTypeMismatchErrorNamesBothTypesReadably()
    {
        var resolver = CreateResolver();
        var builder = new HandlerMiddlewareBuilder(resolver, resolver, typeof(Envelope<Order>), null);

        var exception = Should.Throw<InvalidOperationException>(
            () => builder.UseExactlyOnce<Envelope<string>>("envelope-lock", deduplicationKeySelector: m => m.Data));

        exception.Message.ShouldContain("UseExactlyOnce<Envelope<String>> was configured");
        exception.Message.ShouldContain($"'{EnvelopeOfOrder}'");
        exception.Message.ShouldContain("Use UseExactlyOnce<Envelope<Order>>(\"envelope-lock\", ...)");
        exception.Message.ShouldNotContain("`1");
    }

    [Test]
    public void ThePipelineWithoutAHandlerErrorNamesTheTypeReadably()
    {
        var resolver = CreateResolver();
        var builder = new HandlerMiddlewareBuilder(resolver, resolver, typeof(Envelope<Order>), null)
            .UseExactlyOnce<Envelope<Order>>("envelope-lock", deduplicationKeySelector: m => m.Data.OrderRef);

        var exception = Should.Throw<InvalidOperationException>(() => builder.Build());

        exception.Message.ShouldContain($"'{EnvelopeOfOrder}'");
        exception.Message.ShouldContain("UseDefaults<Envelope<Order>>(handlerType)");
        exception.Message.ShouldContain("UseHandler<Envelope<Order>>()");
        exception.Message.ShouldNotContain("`1");
    }

    [Test]
    public async Task TheEmptyKeyLogNamesTheTypeReadably()
    {
        var logs = new FakeLogCollector();

        var middleware = new HandlerMiddlewareBuilder(CreateResolver(logs), CreateResolver(logs))
            .UseExactlyOnce<Envelope<Order>>("envelope-lock", deduplicationKeySelector: m => m.Data.OrderRef)
            .Build();

        var result = await middleware.RunAsync(
            CreateContext(new Envelope<Order> { Data = new Order() }, typeof(Envelope<Order>)),
            null,
            CancellationToken.None);

        result.ShouldBeFalse();
        var error = logs.GetSnapshot().Where(r => r.Level == LogLevel.Error).ShouldHaveSingleItem();
        error.Message.ShouldContain($"'{EnvelopeOfOrder}'");
        error.Message.ShouldNotContain("`1");
    }

    [Test]
    public async Task TheUnexpectedMessageTypeLogNamesBothTypesReadably()
    {
        var logs = new FakeLogCollector();

        var middleware = new HandlerMiddlewareBuilder(CreateResolver(logs), CreateResolver(logs))
            .UseExactlyOnce<Envelope<Order>>("envelope-lock", deduplicationKeySelector: m => m.Data.OrderRef)
            .Build();

        var result = await middleware.RunAsync(
            CreateContext(new Envelope<string> { Data = "x" }, typeof(Envelope<string>)),
            null,
            CancellationToken.None);

        result.ShouldBeFalse();
        var error = logs.GetSnapshot().Where(r => r.Level == LogLevel.Error).ShouldHaveSingleItem();
        error.Message.ShouldContain($"'{EnvelopeOfOrder}'");
        error.Message.ShouldContain(
            $"'{typeof(WhenUsingExactlyOnceWithGenericMessageTypes).FullName}+Envelope<System.String>'");
        error.Message.ShouldNotContain("`1");
    }

    private InMemoryServiceResolver CreateResolver(FakeLogCollector logs = null)
        => new(sc => sc
            .AddLogging(l =>
            {
                l.AddTextWriter(OutputHelper);
                if (logs != null)
                {
                    l.AddProvider(new FakeLoggerProvider(logs));
                }
            })
            .AddSingleton<IMessageLockAsync>(new FakeMessageLock()));

    private static HandleMessageContext CreateContext(object message, Type messageType)
        => new(
            "test-queue",
            new Message { MessageId = "sqs-message-1" },
            message,
            messageType,
            new FakeVisibilityUpdater(),
            new FakeMessageDeleter(),
            new Uri("http://test-queue"),
            new MessageAttributes());
}
