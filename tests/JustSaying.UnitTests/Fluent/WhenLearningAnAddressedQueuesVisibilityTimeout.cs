using System.Net;
using Amazon.SQS;
using Amazon.SQS.Model;
using JustSaying.Fluent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace JustSaying.UnitTests.Fluent;

/// <summary>
/// A queue addressed by URL or ARN learns its visibility timeout on startup, so its messages can have
/// their visibility renewed: declared by the subscription, or else read from the queue.
/// </summary>
public class WhenLearningAnAddressedQueuesVisibilityTimeout
{
    private const string QueueUrl = "https://sqs.eu-west-1.amazonaws.com/123456789012/orders";

    private readonly IAmazonSQS _sqs = Substitute.For<IAmazonSQS>();
    private readonly FakeLogger _logger = new();

    [Test]
    public async Task It_Is_Read_From_The_Queue()
    {
        QueueHasVisibilityTimeout(45);
        var queue = CreateQueue();

        await queue.CreateSubscriberStartupTask(declaredVisibilityTimeout: null, checkExistence: false, _logger)(CancellationToken.None);

        queue.VisibilityTimeout.ShouldBe(TimeSpan.FromSeconds(45));
        await _sqs.Received(1).GetQueueAttributesAsync(
            Arg.Is<GetQueueAttributesRequest>(r => r.QueueUrl == QueueUrl && r.AttributeNames.Contains("VisibilityTimeout")),
            Arg.Any<CancellationToken>());
        _logger.Collector.Count.ShouldBe(0);
    }

    [Test]
    public async Task A_Declared_One_Is_Used_Without_Reading_The_Queue()
    {
        var queue = CreateQueue();

        await queue.CreateSubscriberStartupTask(TimeSpan.FromSeconds(20), checkExistence: false, _logger)(CancellationToken.None);

        queue.VisibilityTimeout.ShouldBe(TimeSpan.FromSeconds(20));
        await _sqs.DidNotReceiveWithAnyArgs().GetQueueAttributesAsync(default(GetQueueAttributesRequest), default);
    }

    [Test]
    public void A_Declared_One_Is_Known_Before_Startup()
    {
        var queue = CreateQueue();

        _ = queue.CreateSubscriberStartupTask(TimeSpan.FromSeconds(20), checkExistence: false, _logger);

        queue.VisibilityTimeout.ShouldBe(TimeSpan.FromSeconds(20));
    }

    [Test]
    public async Task A_Declared_One_That_Differs_From_The_Queue_Is_Warned_About_When_The_Existence_Check_Reads_It()
    {
        QueueHasVisibilityTimeout(45);
        var queue = CreateQueue();

        await queue.CreateSubscriberStartupTask(TimeSpan.FromSeconds(20), checkExistence: true, _logger)(CancellationToken.None);

        queue.VisibilityTimeout.ShouldBe(TimeSpan.FromSeconds(20));
        var warning = _logger.LatestRecord;
        warning.Level.ShouldBe(LogLevel.Warning);
        warning.Message.ShouldContain("declared for queue 'orders' (20s) differs from the queue's own (45s)");
    }

    [Test]
    public async Task A_Queue_That_Cannot_Be_Read_Is_Warned_About_And_Startup_Continues()
    {
        _sqs.GetQueueAttributesAsync(Arg.Any<GetQueueAttributesRequest>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new AmazonSQSException("not authorized") { ErrorCode = "AccessDenied", StatusCode = HttpStatusCode.Forbidden });
        var queue = CreateQueue();

        await queue.CreateSubscriberStartupTask(declaredVisibilityTimeout: null, checkExistence: false, _logger)(CancellationToken.None);

        queue.VisibilityTimeout.ShouldBeNull();
        var warning = _logger.LatestRecord;
        warning.Level.ShouldBe(LogLevel.Warning);
        warning.Message.ShouldContain("Could not read the visibility timeout of queue 'orders'");
        warning.Message.ShouldContain("sqs:GetQueueAttributes");
        warning.Message.ShouldContain("WithVisibilityTimeout");
    }

    [Test]
    public async Task A_Queue_That_Cannot_Be_Read_Fails_Startup_When_Its_Existence_Is_Checked()
    {
        _sqs.GetQueueAttributesAsync(Arg.Any<GetQueueAttributesRequest>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new AmazonSQSException("not authorized") { ErrorCode = "AccessDenied", StatusCode = HttpStatusCode.Forbidden });
        var queue = CreateQueue();

        await Should.ThrowAsync<AmazonSQSException>(() => queue.CreateSubscriberStartupTask(null, checkExistence: true, _logger)(CancellationToken.None));
    }

    [Test]
    public async Task A_Missing_Queue_Fails_Startup_Only_When_Its_Existence_Is_Checked()
    {
        _sqs.GetQueueAttributesAsync(Arg.Any<GetQueueAttributesRequest>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new QueueDoesNotExistException("missing"));

        var unchecked_ = CreateQueue();
        await unchecked_.CreateSubscriberStartupTask(null, checkExistence: false, _logger)(CancellationToken.None);
        unchecked_.VisibilityTimeout.ShouldBeNull();

        var exception = await Should.ThrowAsync<InvalidOperationException>(
            () => CreateQueue().CreateSubscriberStartupTask(null, checkExistence: true, _logger)(CancellationToken.None));
        exception.Message.ShouldContain("does not exist");

        await Should.ThrowAsync<InvalidOperationException>(
            () => CreateQueue().CreateSubscriberStartupTask(TimeSpan.FromSeconds(20), checkExistence: true, _logger)(CancellationToken.None));
    }

    [Test]
    [Arguments(0.5)]
    [Arguments(43_201)]
    public void A_Declared_One_Must_Be_One_That_SQS_Allows(double seconds)
    {
        var timeout = TimeSpan.FromSeconds(seconds);

        Should.Throw<ArgumentOutOfRangeException>(() => new QueueSubscriptionBuilder<Order>(QueueDestination.FromUrl(QueueUrl)).WithVisibilityTimeout(timeout));
        Should.Throw<ArgumentOutOfRangeException>(() => new MultiTypeQueueSubscriptionBuilder(QueueDestination.FromUrl(QueueUrl)).WithVisibilityTimeout(timeout));
    }

    [Test]
    public void A_Queue_JustSaying_Owns_Cannot_Declare_One()
    {
        var builder = new QueueSubscriptionBuilder<Order>(QueueDestination.Named("orders"));
        builder.WithVisibilityTimeout(TimeSpan.FromSeconds(20));

        var exception = Should.Throw<InvalidOperationException>(() => ((ISubscriptionBuilder<Order>)builder).Configure(
            new JustSaying.JustSayingBus(
                new MessagingConfig { Region = "eu-west-1" },
                new JustSaying.Messaging.MessageSerialization.SystemTextJsonSerializationFactory(JustSaying.Messaging.MessageSerialization.SystemTextJsonMessageBodySerializer.DefaultJsonSerializerOptions),
                new JustSaying.Messaging.Channels.Receive.MessageReceivePauseSignal(),
                Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance,
                Substitute.For<JustSaying.Messaging.Monitoring.IMessageMonitor>()),
            Substitute.For<JustSaying.IHandlerResolver>(),
            Substitute.For<JustSaying.Fluent.IServiceResolver>(),
            Substitute.For<JustSaying.AwsTools.QueueCreation.IVerifyAmazonQueues>(),
            Substitute.For<JustSaying.AwsTools.IAwsClientFactoryProxy>(),
            Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance));

        exception.Message.ShouldContain("QueueInfrastructure.WithVisibilityTimeout");
    }

    private void QueueHasVisibilityTimeout(int seconds)
        => _sqs.GetQueueAttributesAsync(Arg.Any<GetQueueAttributesRequest>(), Arg.Any<CancellationToken>())
            .Returns(new GetQueueAttributesResponse
            {
                Attributes = new Dictionary<string, string>
                {
                    ["QueueArn"] = "arn:aws:sqs:eu-west-1:123456789012:orders",
                    ["VisibilityTimeout"] = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
                },
            });

    private QueueAddressQueue CreateQueue() => new(QueueAddress.FromUrl(QueueUrl), _sqs);

    public sealed class Order;
}
