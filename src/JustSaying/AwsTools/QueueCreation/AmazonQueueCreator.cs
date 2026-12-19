using Amazon;
using Amazon.SimpleNotificationService;
using Amazon.SQS;
using JustSaying.AwsTools.MessageHandling;
using Microsoft.Extensions.Logging;

namespace JustSaying.AwsTools.QueueCreation;

public class AmazonQueueCreator(IAwsClientFactoryProxy awsClientFactory, ILoggerFactory loggerFactory) : IVerifyAmazonQueues, ISubscribeQueuesToTopics
{
    /// <summary>
    /// Gets or sets the clock the queues this creates use to wait between creation attempts.
    /// </summary>
    internal TimeProvider TimeProvider { get; set; } = TimeProvider.System;

    public QueueWithAsyncStartup EnsureTopicExistsWithQueueSubscribed(
        string region,
        SqsReadConfiguration queueConfig)
    {
        var queueWithStartup = EnsureQueueExists(region, queueConfig);
        var subscribeToTopic = SubscribeQueueToTopic(region, queueConfig, queueWithStartup.Queue);

        async Task StartupTask(CancellationToken cancellationToken)
        {
            await queueWithStartup.StartupTask.Invoke(cancellationToken).ConfigureAwait(false);
            await subscribeToTopic(cancellationToken).ConfigureAwait(false);
        }

        return new QueueWithAsyncStartup(StartupTask, queueWithStartup.Queue);
    }

    /// <inheritdoc />
    Func<CancellationToken, Task> ISubscribeQueuesToTopics.SubscribeQueueToTopic(string region, SqsReadConfiguration queueConfig, ISqsQueue queue)
        => SubscribeQueueToTopic(region, queueConfig, queue);

    // Subscribes a queue that has already been created (its URL and ARN are known by the time the
    // returned task runs) to the topic queueConfig names: a topic in this account is created if needed
    // and allowed to send to the queue; one in another account is only subscribed to.
    private Func<CancellationToken, Task> SubscribeQueueToTopic(string region, SqsReadConfiguration queueConfig, ISqsQueue queue)
    {
        var regionEndpoint = RegionEndpoint.GetBySystemName(region);
        var sqsClient = awsClientFactory.GetAwsClientFactory().GetSqsClient(regionEndpoint);
        var snsClient = awsClientFactory.GetAwsClientFactory().GetSnsClient(regionEndpoint);

        async Task StartupTask(CancellationToken cancellationToken)
        {
            if (TopicExistsInAnotherAccount(queueConfig))
            {
                var arnProvider = new ForeignTopicArnProvider(regionEndpoint,
                    queueConfig.TopicSourceAccount,
                    queueConfig.PublishEndpoint);

                var topicArn = await arnProvider.GetArnAsync().ConfigureAwait(false);
                await SubscribeQueueAndApplyFilterPolicyAsync(snsClient,
                    topicArn,
                    sqsClient,
                    queue.Uri,
                    queueConfig.FilterPolicy,
                    queueConfig.RawMessageDelivery).ConfigureAwait(false);
            }
            else
            {
#pragma warning disable 618
                var eventTopic = new SnsTopicByName(queueConfig.PublishEndpoint, snsClient, loggerFactory);
#pragma warning restore 618
                await eventTopic.CreateAsync(cancellationToken).ConfigureAwait(false);

                await SubscribeQueueAndApplyFilterPolicyAsync(snsClient,
                    eventTopic.Arn,
                    sqsClient,
                    queue.Uri,
                    queueConfig.FilterPolicy,
                    queueConfig.RawMessageDelivery).ConfigureAwait(false);

                var sqsDetails = new SqsPolicyDetails
                {
                    SourceArn = eventTopic.Arn,
                    QueueArn = queue.Arn,
                    QueueUri = queue.Uri
                };
                await SqsPolicy
                    .SaveAsync(sqsDetails, sqsClient)
                    .ConfigureAwait(false);
            }
        }

        return StartupTask;
    }

    private static bool TopicExistsInAnotherAccount(SqsReadConfiguration queueConfig)
    {
        return !string.IsNullOrWhiteSpace(queueConfig.TopicSourceAccount);
    }

    public QueueWithAsyncStartup EnsureQueueExists(
        string region,
        SqsReadConfiguration queueConfig)
    {
        var regionEndpoint = RegionEndpoint.GetBySystemName(region);
        var sqsClient = awsClientFactory.GetAwsClientFactory().GetSqsClient(regionEndpoint);

#pragma warning disable 618
        var queue = new SqsQueueByName(regionEndpoint,
            queueConfig.QueueName,
            sqsClient,
            queueConfig.RetryCountBeforeSendingToErrorQueue,
            loggerFactory)
        {
            TimeProvider = TimeProvider,
        };
#pragma warning restore 618

        var startupTask = new Func<CancellationToken, Task>(ct => queue.EnsureQueueAndErrorQueueExistAndAllAttributesAreUpdatedAsync(
            queueConfig, ct));

        return new QueueWithAsyncStartup(startupTask, queue);
    }

    private static async Task SubscribeQueueAndApplyFilterPolicyAsync(
        IAmazonSimpleNotificationService amazonSimpleNotificationService,
        string topicArn,
        IAmazonSQS amazonSQS,
        Uri queueUrl,
        string filterPolicy,
        bool rawMessageDelivery)
    {
        if (amazonSimpleNotificationService == null) throw new ArgumentNullException(nameof(amazonSimpleNotificationService));
        if (amazonSQS == null) throw new ArgumentNullException(nameof(amazonSQS));
        if (queueUrl == null) throw new ArgumentNullException(nameof(queueUrl));
        if (string.IsNullOrEmpty(topicArn)) throw new ArgumentException($"{nameof(topicArn)} cannot be null or empty.", nameof(topicArn));

        var subscriptionArn = await amazonSimpleNotificationService
            .SubscribeQueueAsync(topicArn, amazonSQS, queueUrl.AbsoluteUri)
            .ConfigureAwait(false);

        var actualFilterPolicy =
            string.IsNullOrWhiteSpace(filterPolicy) ? "{}" : filterPolicy;
        await amazonSimpleNotificationService
            .SetSubscriptionAttributesAsync(subscriptionArn, "FilterPolicy", actualFilterPolicy)
            .ConfigureAwait(false);
        await amazonSimpleNotificationService
            .SetSubscriptionAttributesAsync(subscriptionArn, "RawMessageDelivery", rawMessageDelivery.ToString().ToLowerInvariant())
            .ConfigureAwait(false);
    }
}
