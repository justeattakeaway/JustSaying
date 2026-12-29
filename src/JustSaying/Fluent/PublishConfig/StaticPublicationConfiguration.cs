using JustSaying.Extensions;
using Amazon.SimpleNotificationService;
using JustSaying.AwsTools;
using JustSaying.AwsTools.MessageHandling;
using JustSaying.AwsTools.QueueCreation;
using JustSaying.Messaging;
using JustSaying.Messaging.Compression;
using JustSaying.Messaging.MessageSerialization;
using Microsoft.Extensions.Logging;

#pragma warning disable CS0618

namespace JustSaying.Fluent;

internal sealed class StaticPublicationConfiguration(
    Func<CancellationToken, Task> startupTask,
    IMessagePublisher publisher,
    IMessageBatchPublisher batchPublisher) : ITopicPublisher
{
    public Func<CancellationToken, Task> StartupTask { get; } = startupTask;
    public IMessagePublisher Publisher { get; } = publisher;
    public IMessageBatchPublisher BatchPublisher { get; } = batchPublisher;

    public static StaticPublicationConfiguration Build<T>(
        string topicName,
        Dictionary<string, string> tags,
        SnsWriteConfiguration writeConfiguration,
        IAmazonSimpleNotificationService snsClient,
        ILoggerFactory loggerFactory,
        JustSayingBus bus,
        Func<Exception, object, bool> exceptionHandler = null,
        Func<Exception, IReadOnlyCollection<object>, bool> exceptionBatchHandler = null,
        IServiceResolver serviceResolver = null,
        Func<IServiceResolver, IMessageBodySerializer<T>> serializerFactory = null,
        Func<IMessageTypeRegistry, string> subjectResolver = null,
        SharedPublicationStartup sharedStartup = null) where T : class
    {
        var readConfiguration = new SqsReadConfiguration(SubscriptionType.ToTopic)
        {
            TopicName = topicName
        };

        readConfiguration.ApplyTopicNamingConvention<T>(bus.Config.TopicNamingConvention);

        if (ResourceNameValidator.GetTopicNameError(readConfiguration.TopicName) is { } topicNameError)
        {
            throw new ConfigurationErrorsException($"Invalid configuration. {topicNameError} (in the topic publication for '{typeof(T).ToReadableFullName()}')");
        }

        // Already resolved against the bus default (which self-describing publications don't take).
        var compressionOptions = writeConfiguration.CompressionOptions;
        var serializer = (serializerFactory is null
            ? bus.MessageBodySerializerFactory.GetSerializer<T>()
            : serializerFactory(serviceResolver)).Erase();
        var subject = writeConfiguration.SubjectSet
            ? writeConfiguration.Subject
            : subjectResolver?.Invoke(bus.MessageTypeRegistry) ?? bus.MessageTypeRegistry.GetLogicalName(typeof(T));

        var eventPublisher = new SnsMessagePublisher(
            snsClient,
            new OutboundMessageConverter(
                PublishDestinationType.Topic,
                serializer,
                bus.CompressionRegistry,
                compressionOptions,
                subject,
                writeConfiguration.IsRawMessage,
                writeConfiguration.MaximumMessageSize ?? JustSayingConstants.DefaultSnsMaximumMessageSize),
            loggerFactory,
            exceptionHandler ?? writeConfiguration.HandleException,
            exceptionBatchHandler,
            bus.MessageMetadataProvider)
        {
            MessageResponseLogger = bus.Config.MessageResponseLogger,
            MessageBatchResponseLogger = bus.PublishBatchConfiguration?.MessageBatchResponseLogger
        };

        var ownTopic = new SnsTopicByName(
            readConfiguration.TopicName,
            snsClient,
            loggerFactory)
        {
            Tags = tags,
            MaximumMessageSize = writeConfiguration.MaximumMessageSize
        };

        async Task EnsureTopicAsync(CancellationToken cancellationToken)
        {
            if (writeConfiguration.Encryption != null)
            {
                await ownTopic.CreateWithEncryptionAsync(writeConfiguration.Encryption, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await ownTopic.CreateAsync(cancellationToken).ConfigureAwait(false);
            }

            await ownTopic.EnsurePolicyIsUpdatedAsync(bus.Config.AdditionalSubscriberAccounts)
                .ConfigureAwait(false);

            await ownTopic.ApplyTagsAsync(cancellationToken).ConfigureAwait(false);

            await ownTopic.ApplyMaximumMessageSizeAsync(cancellationToken).ConfigureAwait(false);
        }

        // Publications sharing a topic (a CloudEvents registration's T and CloudEvent<T>) create it once.
        var (snsTopic, ensureTopic) = sharedStartup is null
            ? (ownTopic, EnsureTopicAsync)
            : sharedStartup.GetOrAdd($"topic:{readConfiguration.TopicName}", ownTopic, EnsureTopicAsync);

        async Task StartupTask(CancellationToken cancellationToken)
        {
            await ensureTopic(cancellationToken).ConfigureAwait(false);

            eventPublisher.Arn = snsTopic.Arn;

            loggerFactory.CreateLogger<StaticPublicationConfiguration>().LogInformation(
                "Created SNS topic publisher on topic '{TopicName}' for message type '{MessageType}'.",
                snsTopic.TopicName,
                typeof(T));
        }

        return new StaticPublicationConfiguration(StartupTask, eventPublisher, eventPublisher);
    }
}
