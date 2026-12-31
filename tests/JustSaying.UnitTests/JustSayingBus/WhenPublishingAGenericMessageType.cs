using JustSaying.Messaging;
using JustSaying.TestingFramework;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using NSubstitute;

namespace JustSaying.UnitTests.JustSayingBus;

/// <summary>
/// Errors and logs spell a generic message type as C# does (<c>Envelope&lt;Order&gt;</c>), not with the
/// CLR's <c>Envelope`1[...]</c>.
/// </summary>
public class WhenPublishingAGenericMessageType : GivenAServiceBus
{
    private readonly FakeLogCollector _logs = new();

    public sealed class Order;

    public sealed class Envelope<T> : IEnvelope;

    public interface IEnvelope;

    public interface IAuditable;

    public sealed class AuditedEnvelope<T> : IEnvelope, IAuditable;

    private static readonly string EnvelopeOfOrder =
        $"{typeof(WhenPublishingAGenericMessageType).FullName}+Envelope<{typeof(Order).FullName}>";

    protected override void Given()
    {
        base.Given();
        Config.PublishFailureReAttempts.Returns(2);
        Config.PublishFailureBackoff.Returns(TimeSpan.Zero);
        LoggerFactory = Microsoft.Extensions.Logging.LoggerFactory.Create(lf => lf.AddProvider(new FakeLoggerProvider(_logs)));
    }

    protected override Task WhenAsync() => Task.CompletedTask;

    [Test]
    public async Task TheMissingPublisherErrorNamesTheTypeReadably()
    {
        SystemUnderTest.AddMessagePublisher<SimpleMessage>(Substitute.For<IMessagePublisher>());

        var exception = await Should.ThrowAsync<InvalidOperationException>(
            () => SystemUnderTest.PublishAsync(new Envelope<Order>()));

        AssertReadable(exception.Message);
        AssertReadable(SingleLog(LogLevel.Error).Message);
    }

    [Test]
    public async Task TheMissingBatchPublisherErrorNamesTheTypeReadably()
    {
        SystemUnderTest.AddMessagePublisher<SimpleMessage>(Substitute.For<IMessagePublisher, IMessageBatchPublisher>());

        var exception = await Should.ThrowAsync<InvalidOperationException>(
            () => SystemUnderTest.PublishBatchAsync([new Envelope<Order>()], null, CancellationToken.None));

        AssertReadable(exception.Message);
        AssertReadable(SingleLog(LogLevel.Error).Message);
    }

    [Test]
    public async Task TheAmbiguousPublicationErrorNamesTheTypeReadably()
    {
        SystemUnderTest.AddMessagePublisher<IEnvelope>(Substitute.For<IMessagePublisher>());
        SystemUnderTest.AddMessagePublisher<IAuditable>(Substitute.For<IMessagePublisher>());

        var exception = await Should.ThrowAsync<InvalidOperationException>(
            () => SystemUnderTest.PublishAsync(new AuditedEnvelope<Order>()));

        exception.Message.ShouldContain(
            $"{typeof(WhenPublishingAGenericMessageType).FullName}+AuditedEnvelope<{typeof(Order).FullName}>");
        exception.Message.ShouldNotContain("`1");
    }

    [Test]
    public async Task ThePublishFailureLogsNameTheTypeReadably()
    {
        var publisher = Substitute.For<IMessagePublisher>();
        publisher.PublishAsync(Arg.Any<Envelope<Order>>(), Arg.Any<PublishMetadata>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new TestException("Thrown by test"));
        SystemUnderTest.AddMessagePublisher<Envelope<Order>>(publisher);

        await Should.ThrowAsync<TestException>(() => SystemUnderTest.PublishAsync(new Envelope<Order>()));

        AssertAllReadable(LogLevel.Warning);
        AssertReadable(SingleLog(LogLevel.Error).Message);
    }

    [Test]
    public async Task TheBatchPublishFailureLogsNameTheTypeReadably()
    {
        var publisher = Substitute.For<IMessagePublisher, IMessageBatchPublisher>();
        ((IMessageBatchPublisher)publisher)
            .PublishBatchAsync(Arg.Any<IEnumerable<Envelope<Order>>>(), Arg.Any<PublishBatchMetadata>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new TestException("Thrown by test"));
        SystemUnderTest.AddMessagePublisher<Envelope<Order>>(publisher);

        await Should.ThrowAsync<TestException>(
            () => SystemUnderTest.PublishBatchAsync([new Envelope<Order>()], null, CancellationToken.None));

        AssertAllReadable(LogLevel.Warning);
        AssertReadable(SingleLog(LogLevel.Error).Message);
    }

    private FakeLogRecord SingleLog(LogLevel level)
        => _logs.GetSnapshot().Where(record => record.Level == level).ShouldHaveSingleItem();

    private void AssertAllReadable(LogLevel level)
    {
        var records = _logs.GetSnapshot().Where(record => record.Level == level).ToList();
        records.ShouldNotBeEmpty();
        records.ForEach(record => AssertReadable(record.Message));
    }

    private static void AssertReadable(string message)
    {
        message.ShouldContain(EnvelopeOfOrder);
        message.ShouldNotContain("`1");
    }
}
