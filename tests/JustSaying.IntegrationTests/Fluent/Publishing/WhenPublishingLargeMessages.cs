using System.Globalization;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS.Model;
using JustSaying.AwsTools;
using JustSaying.AwsTools.MessageHandling;
using JustSaying.CloudEvents;
using JustSaying.Fluent;
using JustSaying.Messaging;
using JustSaying.Messaging.Compression;
using JustSaying.TestingFramework;
using Microsoft.Extensions.DependencyInjection;

namespace JustSaying.IntegrationTests.Fluent.Publishing;

/// <summary>
/// SNS accepts 256 KiB unless a topic opts in to more, and SQS accepts 1 MiB, so the limit that messages are
/// compressed and checked against belongs to the destination.
/// </summary>
public class WhenPublishingLargeMessages : IntegrationTestBase
{
    private const int OneMebibyte = 1024 * 1024;
    private const int LargeContentSize = 300 * 1024;

    public sealed class LargePayload
    {
        public string Content { get; set; }
    }

    [Test]
    public async Task Then_A_Topic_With_A_Raised_Maximum_Has_The_Attribute_Set_And_Accepts_The_Message()
    {
        var publisher = CreatePublisher(p => p.WithTopic<SimpleMessage>(
            TopicDestination.Named(UniqueName, t => t.WithMaximumMessageSize(OneMebibyte))));

        await RunActionWithTimeout(async cancellationToken =>
        {
            await publisher.StartAsync(cancellationToken);

            (await GetMaximumMessageSizeAsync()).ShouldBe(OneMebibyte.ToString(CultureInfo.InvariantCulture));
            await publisher.PublishAsync(CreateLargeMessage(), cancellationToken);
        });
    }

    [Test]
    public async Task Then_A_Topic_With_The_Default_Maximum_Rejects_The_Message()
    {
        var publisher = CreatePublisher(p => p.WithTopic<SimpleMessage>(TopicDestination.Named(UniqueName)));

        await RunActionWithTimeout(async cancellationToken =>
        {
            await publisher.StartAsync(cancellationToken);

            var exception = await Should.ThrowAsync<MessageTooLargeException>(
                () => publisher.PublishAsync(CreateLargeMessage(), cancellationToken));

            exception.MaximumMessageSize.ShouldBe(JustSayingConstants.DefaultSnsMaximumMessageSize);
            exception.MessageSize.ShouldBeGreaterThan(LargeContentSize);
            exception.Message.ShouldContain("WithMaximumMessageSize");
        });
    }

    [Test]
    public async Task Then_The_Maximum_Of_A_Dynamically_Named_Topic_Is_Applied_When_It_Is_Created()
    {
        var publisher = CreatePublisher(p => p.WithTopic<SimpleMessage>(
            TopicDestination.ByConvention(t => t.WithMaximumMessageSize(OneMebibyte)),
            c => c.WithTopicName(_ => UniqueName)));

        await RunActionWithTimeout(async cancellationToken =>
        {
            await publisher.StartAsync(cancellationToken);
            await publisher.PublishAsync(CreateLargeMessage(), cancellationToken);

            (await GetMaximumMessageSizeAsync()).ShouldBe(OneMebibyte.ToString(CultureInfo.InvariantCulture));
        });
    }

    [Test]
    public async Task Then_The_Maximum_Of_A_Topic_By_Arn_Can_Be_Described()
    {
        var topicArn = await CreateTopicWithARaisedMaximumAsync();

        var assumingTheDefault = CreatePublisher(p => p.WithTopicArn<SimpleMessage>(topicArn));
        var describingTheTopic = CreatePublisher(p => p.WithTopicArn<SimpleMessage>(topicArn, c => c.WithMaximumMessageSize(OneMebibyte)));

        await RunActionWithTimeout(async cancellationToken =>
        {
            await assumingTheDefault.StartAsync(cancellationToken);
            await describingTheTopic.StartAsync(cancellationToken);

            await Should.ThrowAsync<MessageTooLargeException>(
                () => assumingTheDefault.PublishAsync(CreateLargeMessage(), cancellationToken));
            await describingTheTopic.PublishAsync(CreateLargeMessage(), cancellationToken);
        });
    }

    [Test]
    public async Task Then_Both_Shapes_Of_A_CloudEvent_Use_The_Described_Maximum()
    {
        var topicArn = await CreateTopicWithARaisedMaximumAsync();
        var publisher = CreatePublisher(p => p.WithCloudEventTopic<LargePayload>(
            TopicDestination.FromArn(topicArn),
            "com.example.large",
            new Uri("https://example.com"),
            c => c.WithMaximumMessageSize(OneMebibyte)));

        await RunActionWithTimeout(async cancellationToken =>
        {
            await publisher.StartAsync(cancellationToken);

            var payload = new LargePayload { Content = CreateLargeMessage().Content };
            await publisher.PublishAsync(payload, cancellationToken);
            await publisher.PublishAsync(new CloudEvent<LargePayload>(payload), cancellationToken);
        });
    }

    [Test]
    public void Then_Describing_The_Maximum_Of_An_Owned_Topic_Fails_At_Build()
    {
        Should.Throw<InvalidOperationException>(() => CreatePublisher(p => p.WithTopic<SimpleMessage>(
                TopicDestination.Named(UniqueName),
                c => c.WithMaximumMessageSize(OneMebibyte))))
            .Message.ShouldContain("TopicInfrastructure.WithMaximumMessageSize");
    }

    [Test]
    public async Task Then_The_Maximum_Of_A_Topic_By_Arn_Can_Be_Read_From_The_Topic()
    {
        var topicArn = await CreateTopicWithARaisedMaximumAsync();
        var publisher = CreatePublisher(p => p.WithTopicArn<SimpleMessage>(topicArn, c => c.WithMaximumMessageSizeFromTopic()));

        await RunActionWithTimeout(async cancellationToken =>
        {
            await publisher.StartAsync(cancellationToken);
            await publisher.PublishAsync(CreateLargeMessage(), cancellationToken);

            var exception = await Should.ThrowAsync<MessageTooLargeException>(
                () => publisher.PublishAsync(new SimpleMessage { Content = new string('a', OneMebibyte) }, cancellationToken));

            exception.MaximumMessageSize.ShouldBe(OneMebibyte);
            exception.Message.ShouldContain("read from the topic");
        });
    }

    [Test]
    public async Task Then_The_Maximum_Of_Each_Dynamically_Addressed_Topic_Is_Read()
    {
        var raisedTopicArn = await CreateTopicWithARaisedMaximumAsync();
        var defaultTopicArn = (await CreateClientFactory().GetSnsClient(Region).CreateTopicAsync(
            new CreateTopicRequest { Name = UniqueName + "-default" })).TopicArn;

        var topicArn = raisedTopicArn;
        var publisher = CreatePublisher(p => p.WithTopicArn<SimpleMessage>(
            "arn:aws:sns:eu-west-1:123456789012:template",
            c => c.WithTopicAddress((_, _) => topicArn).WithMaximumMessageSizeFromTopic()));

        await RunActionWithTimeout(async cancellationToken =>
        {
            await publisher.StartAsync(cancellationToken);
            await publisher.PublishAsync(CreateLargeMessage(), cancellationToken);

            topicArn = defaultTopicArn;
            var exception = await Should.ThrowAsync<MessageTooLargeException>(
                () => publisher.PublishAsync(CreateLargeMessage(), cancellationToken));
            exception.MaximumMessageSize.ShouldBe(JustSayingConstants.DefaultSnsMaximumMessageSize);
        });
    }

    [Test]
    public async Task Then_Both_Shapes_Of_A_CloudEvent_Use_The_Maximum_Read_From_The_Topic()
    {
        var topicArn = await CreateTopicWithARaisedMaximumAsync();
        var publisher = CreatePublisher(p => p.WithCloudEventTopic<LargePayload>(
            TopicDestination.FromArn(topicArn),
            "com.example.large",
            new Uri("https://example.com"),
            c => c.WithMaximumMessageSizeFromTopic()));

        await RunActionWithTimeout(async cancellationToken =>
        {
            await publisher.StartAsync(cancellationToken);

            var payload = new LargePayload { Content = CreateLargeMessage().Content };
            await publisher.PublishAsync(payload, cancellationToken);
            await publisher.PublishAsync(new CloudEvent<LargePayload>(payload), cancellationToken);
        });
    }

    [Test]
    public async Task Then_Starting_Fails_If_The_Maximum_Cannot_Be_Read()
    {
        var toTopic = CreatePublisher(p => p.WithTopicArn<SimpleMessage>(
            $"arn:aws:sns:eu-west-1:123456789012:{UniqueName}",
            c => c.WithMaximumMessageSizeFromTopic()));
        var toQueue = CreatePublisher(p => p.WithQueueUrl<SimpleMessage>(
            $"https://sqs.eu-west-1.amazonaws.com/123456789012/{UniqueName}",
            c => c.WithMaximumMessageSizeFromQueue()));

        await RunActionWithTimeout(async cancellationToken =>
        {
            (await Should.ThrowAsync<InvalidOperationException>(() => toTopic.StartAsync(cancellationToken)))
                .Message.ShouldContain("sns:GetTopicAttributes");
            (await Should.ThrowAsync<InvalidOperationException>(() => toQueue.StartAsync(cancellationToken)))
                .Message.ShouldContain("sqs:GetQueueAttributes");
        });
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Then_The_Maximum_Of_A_Queue_Can_Be_Read_From_The_Queue(bool isOwned)
    {
        var queueUrl = (await CreateClientFactory().GetSqsClient(Region).CreateQueueAsync(new CreateQueueRequest
        {
            QueueName = UniqueName,
            Attributes = new Dictionary<string, string> { ["MaximumMessageSize"] = "262144" },
        })).QueueUrl;

        var destination = isOwned ? QueueDestination.Named(UniqueName) : QueueDestination.FromUrl(queueUrl);
        var publisher = CreatePublisher(p => p.WithQueue<SimpleMessage>(destination, c => c.WithMaximumMessageSizeFromQueue()));

        await RunActionWithTimeout(async cancellationToken =>
        {
            await publisher.StartAsync(cancellationToken);
            await publisher.PublishAsync(new SimpleMessage(), cancellationToken);

            var exception = await Should.ThrowAsync<MessageTooLargeException>(
                () => publisher.PublishAsync(CreateLargeMessage(), cancellationToken));

            exception.MaximumMessageSize.ShouldBe(256 * 1024);
            exception.Message.ShouldContain("read from the queue");
        });
    }

    [Test]
    public void Then_Reading_The_Maximum_Of_An_Owned_Topic_Fails_At_Build()
    {
        Should.Throw<InvalidOperationException>(() => CreatePublisher(p => p.WithTopic<SimpleMessage>(
                TopicDestination.Named(UniqueName),
                c => c.WithMaximumMessageSizeFromTopic())))
            .Message.ShouldContain("TopicInfrastructure.WithMaximumMessageSize");
    }

    [Test]
    public void Then_Both_Describing_And_Reading_The_Maximum_Fails_At_Build()
    {
        Should.Throw<InvalidOperationException>(() => CreatePublisher(p => p.WithTopicArn<SimpleMessage>(
                "arn:aws:sns:eu-west-1:123456789012:orders",
                c => c.WithMaximumMessageSize(OneMebibyte).WithMaximumMessageSizeFromTopic())))
            .Message.ShouldContain("use one of them");

        Should.Throw<InvalidOperationException>(() => CreatePublisher(p => p.WithQueue<SimpleMessage>(
                QueueDestination.Named(UniqueName),
                c => c.WithMaximumMessageSize(OneMebibyte).WithMaximumMessageSizeFromQueue())))
            .Message.ShouldContain("use one of them");
    }

    [Test]
    public async Task Then_A_Queue_With_A_Lowered_Maximum_Rejects_The_Message()
    {
        var publisher = CreatePublisher(p => p.WithQueue<SimpleMessage>(
            QueueDestination.Named(UniqueName),
            c => c.WithMaximumMessageSize(256 * 1024)));

        await RunActionWithTimeout(async cancellationToken =>
        {
            await publisher.StartAsync(cancellationToken);

            await Should.ThrowAsync<MessageTooLargeException>(
                () => publisher.PublishAsync(CreateLargeMessage(), cancellationToken));
        });
    }

    [Test]
    public async Task Then_A_Batch_That_Adds_Up_To_More_Than_The_Topic_Accepts_Is_Published()
    {
        var publisher = CreatePublisher(p => p.WithTopic<SimpleMessage>(TopicDestination.Named(UniqueName)));

        await RunActionWithTimeout(async cancellationToken =>
        {
            await publisher.StartAsync(cancellationToken);

            var topicArn = (await CreateClientFactory().GetSnsClient(Region).FindTopicAsync(UniqueName)).TopicArn;
            var queueUrl = await SubscribeRawQueueAsync(topicArn);

            // Each is well within the 256 KiB the topic accepts, but SNS holds the whole request to that limit.
            var messages = Enumerable.Range(0, 10).Select(_ => new SimpleMessage { Content = new string('a', 100 * 1024) }).ToList();
            await publisher.PublishBatchAsync(messages, cancellationToken);

            var attributes = await CreateClientFactory().GetSqsClient(Region).GetQueueAttributesAsync(
                new GetQueueAttributesRequest { QueueUrl = queueUrl, AttributeNames = ["ApproximateNumberOfMessages"] },
                cancellationToken);
            attributes.ApproximateNumberOfMessages.ShouldBe(10);
        });
    }

    /// <summary>
    /// One set of default options shared between topics and queues follows the limit of each: a message that has
    /// to be compressed to fit a topic goes to a queue as it is.
    /// </summary>
    [Test]
    public async Task Then_Shared_Default_Compression_Options_Follow_Each_Destination()
    {
        var sqs = CreateClientFactory().GetSqsClient(Region);

        var toTopic = CreatePublisher(p => p.WithTopic<SimpleMessage>(TopicDestination.Named(UniqueName)), Compression);
        var toQueue = CreatePublisher(p => p.WithQueue<SimpleMessage>(QueueDestination.Named(UniqueName)), Compression);

        await RunActionWithTimeout(async cancellationToken =>
        {
            await toTopic.StartAsync(cancellationToken);
            await toQueue.StartAsync(cancellationToken);

            var topicArn = (await CreateClientFactory().GetSnsClient(Region).FindTopicAsync(UniqueName)).TopicArn;
            var topicQueueUrl = await SubscribeRawQueueAsync(topicArn);
            var queueUrl = (await sqs.GetQueueUrlAsync(UniqueName, cancellationToken)).QueueUrl;

            await toTopic.PublishAsync(CreateLargeMessage(), cancellationToken);
            await toQueue.PublishAsync(CreateLargeMessage(), cancellationToken);

            (await ReceiveAsync(topicQueueUrl)).MessageAttributes.ShouldContainKey(MessageAttributeKeys.ContentEncoding);
            (await ReceiveAsync(queueUrl)).MessageAttributes?.ContainsKey(MessageAttributeKeys.ContentEncoding).ShouldNotBe(true);
        });

        async Task<Message> ReceiveAsync(string queueUrl)
        {
            var response = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest
            {
                QueueUrl = queueUrl,
                MessageAttributeNames = ["All"],
                WaitTimeSeconds = 5,
            });

            return response.Messages.ShouldHaveSingleItem();
        }
    }

    private static PublishCompressionOptions Compression => new() { CompressionEncoding = ContentEncodings.GzipBase64 };

    private static SimpleMessage CreateLargeMessage() => new() { Content = new string('a', LargeContentSize) };

    private IMessagePublisher CreatePublisher(Action<PublicationsBuilder> publications, PublishCompressionOptions defaultCompression = null)
    {
        var services = GivenJustSaying()
            .ConfigureJustSaying(builder => builder.Publications(publications))
            .AddSingleton(new MessagingConfig { DefaultCompressionOptions = defaultCompression });

        services.AddJustSayingCloudEvents();

        return services.BuildServiceProvider().GetRequiredService<IMessagePublisher>();
    }

    private async Task<string> CreateTopicWithARaisedMaximumAsync()
    {
        var sns = CreateClientFactory().GetSnsClient(Region);
        var topicArn = (await sns.CreateTopicAsync(new CreateTopicRequest { Name = UniqueName })).TopicArn;
        await sns.SetTopicAttributesAsync(topicArn, "MaximumMessageSize", OneMebibyte.ToString(CultureInfo.InvariantCulture));

        return topicArn;
    }

    private async Task<string> GetMaximumMessageSizeAsync()
    {
        var sns = CreateClientFactory().GetSnsClient(Region);
        var topic = await sns.FindTopicAsync(UniqueName);
        var attributes = (await sns.GetTopicAttributesAsync(topic.TopicArn)).Attributes;

        return attributes.TryGetValue("MaximumMessageSize", out var value) ? value : null;
    }

    private async Task<string> SubscribeRawQueueAsync(string topicArn)
    {
        var sqs = CreateClientFactory().GetSqsClient(Region);
        var queueUrl = (await sqs.CreateQueueAsync(new CreateQueueRequest { QueueName = UniqueName + "-capture" })).QueueUrl;
        var queueArn = (await sqs.GetQueueAttributesAsync(
            new GetQueueAttributesRequest { QueueUrl = queueUrl, AttributeNames = ["QueueArn"] })).Attributes["QueueArn"];

        await CreateClientFactory().GetSnsClient(Region).SubscribeAsync(new SubscribeRequest
        {
            TopicArn = topicArn,
            Protocol = "sqs",
            Endpoint = queueArn,
            Attributes = new Dictionary<string, string> { ["RawMessageDelivery"] = "true" },
        });

        return queueUrl;
    }
}
