using System.Collections.Concurrent;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS;
using Amazon.SQS.Model;
using JustSaying.AwsTools;
using JustSaying.AwsTools.MessageHandling;
using JustSaying.Fluent;
using JustSaying.Messaging;
using JustSaying.Messaging.Compression;
using JustSaying.Messaging.MessageSerialization;
using JustSaying.TestingFramework;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace JustSaying.UnitTests.AwsTools.MessageHandling;

public class WhenReadingTheMaximumMessageSize
{
    private const string TopicArn = "arn:aws:sns:eu-west-1:123456789012:orders";
    private static readonly Uri QueueUrl = new("https://sqs.eu-west-1.amazonaws.com/123456789012/orders");

    [Test]
    public async Task TheAttributeOfATopicIsUsed()
    {
        var sns = Substitute.For<IAmazonSimpleNotificationService>();
        sns.GetTopicAttributesAsync(TopicArn, Arg.Any<CancellationToken>())
            .Returns(new GetTopicAttributesResponse { Attributes = new() { ["MaximumMessageSize"] = "524288" } });

        (await DestinationMaximumMessageSize.ReadFromTopicAsync(sns, TopicArn, CancellationToken.None)).ShouldBe(512 * 1024);
    }

    [Test]
    public async Task ATopicWithoutTheAttributeHasTheDefault()
    {
        var sns = Substitute.For<IAmazonSimpleNotificationService>();
        sns.GetTopicAttributesAsync(TopicArn, Arg.Any<CancellationToken>())
            .Returns(new GetTopicAttributesResponse { Attributes = null });

        (await DestinationMaximumMessageSize.ReadFromTopicAsync(sns, TopicArn, CancellationToken.None))
            .ShouldBe(JustSayingConstants.DefaultSnsMaximumMessageSize);
    }

    [Test]
    public async Task AFailureNamesThePermissionThatIsNeeded()
    {
        var sns = Substitute.For<IAmazonSimpleNotificationService>();
        sns.GetTopicAttributesAsync(TopicArn, Arg.Any<CancellationToken>()).ThrowsAsync(new AuthorizationErrorException("Denied"));
        var sqs = Substitute.For<IAmazonSQS>();
        sqs.GetQueueAttributesAsync(Arg.Any<GetQueueAttributesRequest>(), Arg.Any<CancellationToken>()).ThrowsAsync(new AmazonSQSException("Denied"));

        var fromTopic = await Should.ThrowAsync<InvalidOperationException>(
            () => DestinationMaximumMessageSize.ReadFromTopicAsync(sns, TopicArn, CancellationToken.None));
        fromTopic.Message.ShouldContain(TopicArn);
        fromTopic.Message.ShouldContain("sns:GetTopicAttributes");
        fromTopic.InnerException.ShouldBeOfType<AuthorizationErrorException>();

        var fromQueue = await Should.ThrowAsync<InvalidOperationException>(
            () => DestinationMaximumMessageSize.ReadFromQueueAsync(sqs, QueueUrl, CancellationToken.None));
        fromQueue.Message.ShouldContain(QueueUrl.AbsoluteUri);
        fromQueue.Message.ShouldContain("sqs:GetQueueAttributes");
        fromQueue.InnerException.ShouldBeOfType<AmazonSQSException>();
    }

    [Test]
    public async Task PublicationsThatShareADestinationReadItOnce()
    {
        var reads = 0;
        var shared = new SharedPublicationStartup();
        var first = CreateConverter();
        var second = CreateConverter();

        Func<CancellationToken, Task> CreateStartupTask(OutboundMessageConverter converter)
            => DestinationMaximumMessageSize.CreateStartupTask(converter, shared, TopicArn, _ =>
            {
                reads++;
                return Task.FromResult(512 * 1024);
            });

        await CreateStartupTask(first)(CancellationToken.None);
        await CreateStartupTask(second)(CancellationToken.None);

        reads.ShouldBe(1);
        first.MaximumMessageSize.ShouldBe(512 * 1024);
        second.MaximumMessageSize.ShouldBe(512 * 1024);
    }

    [Test]
    public async Task ADynamicTopicAddressIsReadOnceHoweverManyMessagesArePublishedToIt()
    {
        var reads = new ConcurrentQueue<string>();
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var publisher = CreateDynamicPublisher(async topicArn =>
        {
            reads.Enqueue(topicArn);
            await release.Task;
        });

        var publishes = Enumerable.Range(0, 5)
            .Select(_ => publisher.PublishAsync(new SimpleMessage(), CancellationToken.None))
            .ToList();

        publishes.ShouldAllBe(x => !x.IsCompleted);
        release.SetResult(true);
        await Task.WhenAll(publishes);
        await publisher.PublishBatchAsync([new SimpleMessage()], null, CancellationToken.None);

        reads.ShouldBe([TopicArn]);
    }

    [Test]
    public async Task ADynamicTopicAddressThatCouldNotBeReadIsReadAgain()
    {
        var reads = 0;
        var publisher = CreateDynamicPublisher(_ => ++reads == 1
            ? Task.FromException(new InvalidOperationException("Denied"))
            : Task.CompletedTask);

        await Should.ThrowAsync<InvalidOperationException>(() => publisher.PublishAsync(new SimpleMessage(), CancellationToken.None));
        await publisher.PublishAsync(new SimpleMessage(), CancellationToken.None);

        reads.ShouldBe(2);
    }

    private static DynamicAddressMessagePublisher CreateDynamicPublisher(Func<string, Task> startup)
        => new(
            TopicArn,
            (template, _) => template,
            topicArn =>
            {
                var publisher = new SnsMessagePublisher(
                    topicArn,
                    Substitute.For<IAmazonSimpleNotificationService>(),
                    CreateConverter(),
                    NullLoggerFactory.Instance,
                    null,
                    null);

                return new StaticAddressPublicationConfiguration(publisher, publisher, _ => startup(topicArn));
            },
            NullLoggerFactory.Instance);

    private static OutboundMessageConverter CreateConverter()
        => new(
            PublishDestinationType.Topic,
            SimpleMessage.Serializer.Erase(),
            new MessageCompressionRegistry(),
            new PublishCompressionOptions(),
            nameof(SimpleMessage),
            isRawMessage: false,
            JustSayingConstants.DefaultSnsMaximumMessageSize);
}
