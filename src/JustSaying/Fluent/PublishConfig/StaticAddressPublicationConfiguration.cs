using Amazon;
using JustSaying.AwsTools;
using JustSaying.AwsTools.MessageHandling;
using JustSaying.Messaging;
using Microsoft.Extensions.Logging;

namespace JustSaying.Fluent;

internal sealed class StaticAddressPublicationConfiguration(
    IMessagePublisher publisher,
    IMessageBatchPublisher batchPublisher,
    Func<CancellationToken, Task> startupTask = null) : ITopicAddressPublisher
{
    /// <summary>
    /// Gets what has to run before publishing, or <see langword="null"/> if there is nothing to.
    /// </summary>
    public Func<CancellationToken, Task> StartupTask { get; } = startupTask;
    public IMessagePublisher Publisher { get; } = publisher;
    public IMessageBatchPublisher BatchPublisher { get; } = batchPublisher;

    public static StaticAddressPublicationConfiguration Build<T>(
        string topicAddress,
        IAwsClientFactory clientFactory,
        OutboundMessageConverter messageConverter,
        ILoggerFactory loggerFactory,
        JustSayingBus bus,
        Func<Exception, object, bool> exceptionHandler,
        Func<Exception, IReadOnlyCollection<object>, bool> exceptionBatchHandler,
        bool readMaximumMessageSize = false,
        SharedPublicationStartup sharedStartup = null)
    {
        var topicArn = Arn.Parse(topicAddress);
        var snsClient = clientFactory.GetSnsClient(RegionEndpoint.GetBySystemName(topicArn.Region));

        var eventPublisher = new SnsMessagePublisher(
            topicAddress,
            snsClient,
            messageConverter,
            loggerFactory,
            exceptionHandler,
            exceptionBatchHandler,
            bus.MessageMetadataProvider)
        {
            MessageResponseLogger = bus.Config.MessageResponseLogger,
            MessageBatchResponseLogger = bus.PublishBatchConfiguration?.MessageBatchResponseLogger
        };

        var startupTask = readMaximumMessageSize
            ? DestinationMaximumMessageSize.CreateStartupTask(
                messageConverter,
                sharedStartup,
                topicAddress,
                cancellationToken => DestinationMaximumMessageSize.ReadFromTopicAsync(snsClient, topicAddress, cancellationToken))
            : null;

        return new StaticAddressPublicationConfiguration(eventPublisher, eventPublisher, startupTask);
    }
}
