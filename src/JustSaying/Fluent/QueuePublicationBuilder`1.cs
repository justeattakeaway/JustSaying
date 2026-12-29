using Amazon;
using JustSaying.AwsTools;
using JustSaying.Extensions;
using JustSaying.AwsTools.MessageHandling;
using JustSaying.AwsTools.QueueCreation;
using JustSaying.Messaging;
using JustSaying.Messaging.MessageSerialization;
using JustSaying.Messaging.Metadata;
using JustSaying.Messaging.Middleware;
using Microsoft.Extensions.Logging;

namespace JustSaying.Fluent;

/// <summary>
/// A builder for a queue publication's publish-time behaviour. The destination — which queue, and
/// (when JustSaying owns it) how to create it — is a <see cref="QueueDestination"/> value supplied at
/// registration; this builder is the same whether the queue is created by JustSaying or already
/// exists, and exposes no infrastructure configuration. This class cannot be inherited.
/// </summary>
/// <typeparam name="T">
/// The type of the message published to the queue.
/// </typeparam>
public sealed class QueuePublicationBuilder<T> : IPublicationBuilder<T> where T : class
{
    private readonly QueueDestination _destination;

    private string QueueName { get; set; }

    private string Subject { get; set; }

    private bool SubjectSet { get; set; }

    private PublishCompressionOptions CompressionOptions { get; set; }

    private int? MaximumMessageSize { get; set; }

    private bool _isRawMessage;

    private bool _shouldCheckQueueExistence;

    private bool _readMaximumMessageSize;

    private Action<PublishMiddlewareBuilder> MiddlewareConfiguration { get; set; }

    /// <summary>
    /// An optional custom serializer for this publication, used instead of the per-type default from
    /// the bus's serialization factory. Built from the bus's <see cref="IServiceResolver"/> so a
    /// serializer package can resolve its own serialization services from the container without
    /// replacing the app-wide factory. Internal extensibility seam for serializer packages (such as
    /// JustSaying.CloudEvents, which exposes it via <c>WithCloudEventQueue&lt;T&gt;</c>).
    /// </summary>
    internal Func<IServiceResolver, IMessageBodySerializer<T>> SerializerOverride { get; set; }

    /// <summary>
    /// An optional resolver for the <c>Subject</c> written into the queue envelope, used instead of the
    /// logical name of <typeparamref name="T"/>. Internal extensibility seam used by wrapper
    /// publications so the subject reflects the payload type rather than the wrapper type.
    /// </summary>
    internal Func<IMessageTypeRegistry, string> SubjectResolver { get; set; }

    /// <summary>
    /// An optional resolver for the queue name, applied when no explicit name is set — instead of the
    /// naming convention keyed on <typeparamref name="T"/>. Internal extensibility seam used by wrapper
    /// publications (such as CloudEvents envelopes) so the queue is named after the payload type rather
    /// than the wrapper type.
    /// </summary>
    internal Func<JustSaying.Naming.IQueueNamingConvention, string> QueueNameResolver { get; set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="QueuePublicationBuilder{T}"/> class.
    /// </summary>
    internal QueuePublicationBuilder()
        : this(QueueDestination.ByConvention())
    { }

    /// <summary>
    /// Initializes a new instance of the <see cref="QueuePublicationBuilder{T}"/> class for the
    /// specified destination.
    /// </summary>
    /// <param name="destination">The queue the publication targets.</param>
    internal QueuePublicationBuilder(QueueDestination destination)
    {
        _destination = destination ?? throw new ArgumentNullException(nameof(destination));
    }

    /// <summary>
    /// Configures the SQS queue name, rather than using the naming convention. Equivalent to
    /// registering the publication against <see cref="QueueDestination.Named(string)"/>.
    /// </summary>
    /// <param name="name">The name of the queue to publish to.</param>
    /// <returns>
    /// The current <see cref="QueuePublicationBuilder{T}"/>.
    /// </returns>
    public QueuePublicationBuilder<T> WithQueueName(string name)
    {
        QueueName = name ?? throw new ArgumentNullException(nameof(name));
        return this;
    }

    /// <summary>
    /// Configures the <c>Subject</c> written into the queue envelope, instead of the message type's
    /// logical name.
    /// </summary>
    /// <param name="subject">The subject to write.</param>
    /// <returns>The current <see cref="QueuePublicationBuilder{T}"/>.</returns>
    public QueuePublicationBuilder<T> WithSubject(string subject)
    {
        Subject = subject;
        SubjectSet = true;
        return this;
    }

    /// <summary>
    /// Sets the compression options for publishing messages.
    /// </summary>
    /// <param name="compressionOptions">The compression options to use when publishing messages.</param>
    /// <returns>The current <see cref="QueuePublicationBuilder{T}"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="compressionOptions"/> is <see langword="null"/>.</exception>
    public QueuePublicationBuilder<T> WithCompression(PublishCompressionOptions compressionOptions)
    {
        CompressionOptions = compressionOptions ?? throw new ArgumentNullException(nameof(compressionOptions));
        return this;
    }

    /// <summary>
    /// Describes the maximum size of a message the queue accepts. Only needed when the queue's
    /// <c>MaximumMessageSize</c> attribute has been set below the SQS default of 1 MiB, which is common for queues
    /// created by infrastructure tooling that still defaults to 256 KiB.
    /// </summary>
    /// <param name="maximumMessageSize">The maximum message size, in bytes.</param>
    /// <returns>The current <see cref="QueuePublicationBuilder{T}"/>.</returns>
    /// <remarks>
    /// This doesn't configure the queue, whether or not JustSaying owns it. It is the limit that messages are
    /// compressed to fit. It doesn't affect batching: SQS allows a batch to add up to 1 MiB whatever the queue's limit.
    /// Use <see cref="WithMaximumMessageSizeFromQueue"/> to read it from the queue instead.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="maximumMessageSize"/> is outside the range SQS accepts, 1 KiB to 1 MiB.
    /// </exception>
    public QueuePublicationBuilder<T> WithMaximumMessageSize(int maximumMessageSize)
    {
        MaximumMessageSize = MaximumMessageSizeValidator.ValidateForQueue(maximumMessageSize);
        return this;
    }

    /// <summary>
    /// Reads the maximum size of a message the queue accepts from its <c>MaximumMessageSize</c> attribute, instead of
    /// assuming the SQS default of 1 MiB or describing it using <see cref="WithMaximumMessageSize(int)"/>.
    /// </summary>
    /// <returns>The current <see cref="QueuePublicationBuilder{T}"/>.</returns>
    /// <remarks>
    /// This requires the <c>sqs:GetQueueAttributes</c> permission. The attribute is read once, when the bus starts,
    /// which fails if it can't be read.
    /// </remarks>
    public QueuePublicationBuilder<T> WithMaximumMessageSizeFromQueue()
    {
        _readMaximumMessageSize = true;
        return this;
    }

    /// <summary>
    /// Publishes the message body to the queue verbatim, without JustSaying's
    /// <c>{ "Message", "Subject" }</c> queue envelope.
    /// </summary>
    /// <returns>
    /// The current <see cref="QueuePublicationBuilder{T}"/>.
    /// </returns>
    public QueuePublicationBuilder<T> WithRawMessages()
    {
        _isRawMessage = true;
        return this;
    }

    /// <summary>
    /// Checks that the configured SQS queue exists before the bus starts publishing messages. Only
    /// applicable for a pre-existing queue (a queue JustSaying owns is created on startup).
    /// </summary>
    /// <returns>
    /// The current <see cref="QueuePublicationBuilder{T}"/>.
    /// </returns>
    public QueuePublicationBuilder<T> WithQueueExistenceCheck()
    {
        _shouldCheckQueueExistence = true;
        return this;
    }

    /// <summary>
    /// Configures the publish middleware pipeline for this publication.
    /// </summary>
    /// <param name="middlewareConfiguration">A delegate to configure the publish middleware pipeline.</param>
    /// <returns>The current <see cref="QueuePublicationBuilder{T}"/>.</returns>
    public QueuePublicationBuilder<T> WithMiddlewareConfiguration(
        Action<PublishMiddlewareBuilder> middlewareConfiguration)
    {
        MiddlewareConfiguration = middlewareConfiguration;
        return this;
    }

    /// <summary>
    /// Copies this builder's publish-time configuration onto another publication's builder. Internal
    /// extensibility seam used by wrapper publications (such as CloudEvents, which registers a <c>T</c>
    /// and a <c>CloudEvent&lt;T&gt;</c> publication from one configure callback). The serializer,
    /// subject and queue name resolvers are not copied: they are the wrapper's own.
    /// </summary>
    /// <summary>
    /// An optional startup shared with other publications to the same queue, so it is created and its
    /// attributes converged (or, for a pre-existing queue, its existence checked) once between them.
    /// Internal extensibility seam used by wrapper publications (such as CloudEvents, which registers a
    /// <c>T</c> and a <c>CloudEvent&lt;T&gt;</c> publication to one queue).
    /// </summary>
    internal SharedPublicationStartup SharedStartup { get; set; }

    internal void MirrorTo<TOther>(QueuePublicationBuilder<TOther> target)
        where TOther : class
    {
        target.QueueName = QueueName;
        target.Subject = Subject;
        target.SubjectSet = SubjectSet;
        target.CompressionOptions = CompressionOptions;
        target.MaximumMessageSize = MaximumMessageSize;
        target._isRawMessage = _isRawMessage;
        target._shouldCheckQueueExistence = _shouldCheckQueueExistence;
        target._readMaximumMessageSize = _readMaximumMessageSize;
        target.MiddlewareConfiguration = MiddlewareConfiguration;
    }

    /// <inheritdoc />
    void IPublicationBuilder<T>.Configure(
        JustSayingBus bus,
        IAwsClientFactoryProxy proxy,
        ILoggerFactory loggerFactory,
        IServiceResolver serviceResolver)
    {
        var logger = loggerFactory.CreateLogger<QueuePublicationBuilder<T>>();

        logger.LogInformation("Adding SQS publisher for message type '{MessageType}'.",
            typeof(T));

        if (_readMaximumMessageSize && MaximumMessageSize is not null)
        {
            throw new InvalidOperationException(
                $"The queue's maximum message size is set by both {nameof(WithMaximumMessageSize)} and {nameof(WithMaximumMessageSizeFromQueue)}; use one of them.");
        }

        var config = bus.Config;
        var compressionRegistry = bus.CompressionRegistry;
        var subject = SubjectSet
            ? Subject
            : SubjectResolver?.Invoke(bus.MessageTypeRegistry) ?? bus.MessageTypeRegistry.GetLogicalName(typeof(T));

        var serializer = SerializerOverride is null
            ? bus.MessageBodySerializerFactory.GetSerializer<T>()
            : SerializerOverride(serviceResolver);
        // A self-describing serializer (for example CloudEvents) already carries the message's type
        // metadata, so the {Message, Subject} queue envelope would just double-wrap it.
        var isSelfDescribing = serializer is ISelfDescribingMessageBodySerializer;
        var isRawMessage = _isRawMessage || isSelfDescribing;
        var compressionOptions = PublicationCompression.Resolve<T>(CompressionOptions, config.DefaultCompressionOptions, isSelfDescribing);
        CompressionEncodingValidator.ValidateEncoding(compressionRegistry, compressionOptions);

        if (isSelfDescribing && !_isRawMessage)
        {
            logger.LogInformation(
                "Publishing '{MessageType}' to the queue without the queue envelope because its serializer is self-describing.",
                typeof(T));
        }

        var metadataRegistry = serviceResolver.ResolveOptionalService<IMessagingMetadataRegistry>() as MessagingMetadataRegistry;

        if (_destination.IsAddress)
        {
            ConfigureForAddress(bus, proxy, loggerFactory, logger, compressionRegistry, compressionOptions, subject, serializer, isRawMessage, metadataRegistry);
        }
        else
        {
            ConfigureForOwnedQueue(bus, proxy, loggerFactory, logger, compressionRegistry, compressionOptions, subject, serializer, isRawMessage, metadataRegistry);
        }

        if (MiddlewareConfiguration != null)
        {
            var middlewareBuilder = new PublishMiddlewareBuilder(serviceResolver);
            middlewareBuilder.Configure(MiddlewareConfiguration);
            bus.AddPublishMiddleware<T>(middlewareBuilder.Build());
        }
    }

    private void ConfigureForOwnedQueue(
        JustSayingBus bus,
        IAwsClientFactoryProxy proxy,
        ILoggerFactory loggerFactory,
        ILogger logger,
        Messaging.Compression.MessageCompressionRegistry compressionRegistry,
        PublishCompressionOptions compressionOptions,
        string subject,
        IMessageBodySerializer<T> serializer,
        bool isRawMessage,
        MessagingMetadataRegistry metadataRegistry)
    {
        if (_shouldCheckQueueExistence)
        {
            throw new InvalidOperationException(
                $"{nameof(WithQueueExistenceCheck)} only applies to a pre-existing queue; a queue JustSaying owns is created on startup.");
        }

        if (QueueName is not null && _destination.Name is not null)
        {
            throw new InvalidOperationException(
                $"The queue is named both by the {nameof(QueueDestination)} destination ('{_destination.Name}') and {nameof(WithQueueName)} ('{QueueName}'); name it once.");
        }

        var config = bus.Config;
        var region = config.Region ?? throw new InvalidOperationException($"Config cannot have a blank entry for the {nameof(config.Region)} property.");

        var writeConfiguration = new SqsWriteConfiguration
        {
            QueueName = QueueName ?? _destination.Name ?? string.Empty,
        };

        _destination.Infrastructure?.Apply(writeConfiguration);

        if (string.IsNullOrEmpty(writeConfiguration.QueueName) && QueueNameResolver is not null)
        {
            writeConfiguration.QueueName = QueueNameResolver(config.QueueNamingConvention);
        }
        writeConfiguration.ApplyQueueNamingConvention<T>(config.QueueNamingConvention);
        writeConfiguration.Validate($"queue publication for '{typeof(T).ToReadableFullName()}' to queue '{writeConfiguration.QueueName}'");

        var regionEndpoint = RegionEndpoint.GetBySystemName(region);
        var sqsClient = proxy.GetAwsClientFactory().GetSqsClient(regionEndpoint);

        var messageConverter = CreateMessageConverter(serializer, compressionRegistry, compressionOptions, subject, isRawMessage);
        var eventPublisher = new SqsMessagePublisher(
            sqsClient,
            messageConverter,
            loggerFactory,
            bus.MessageMetadataProvider)
        {
            MessageResponseLogger = config.MessageResponseLogger,
            MessageBatchResponseLogger = bus.PublishBatchConfiguration?.MessageBatchResponseLogger
        };

#pragma warning disable 618
        var ownQueue = new SqsQueueByName(
            regionEndpoint,
            writeConfiguration.QueueName,
            sqsClient,
            writeConfiguration.RetryCountBeforeSendingToErrorQueue,
            loggerFactory)
        {
            TimeProvider = bus.TimeProvider,
        };
#pragma warning restore 618

        var tags = _destination.Infrastructure?.Tags;

        async Task EnsureQueueAsync(CancellationToken cancellationToken)
        {
            // The queue is created and updated the same way as a subscription's, except that an existing
            // queue only converges the settings the destination declares: a point-to-point queue is
            // usually shared with a subscriber in another service, so the defaults are used to create
            // it, never to reset settings that subscriber owns.
            var queueConfig = await ownQueue.GetCurrentConfigurationAsync(cancellationToken).ConfigureAwait(false);
            if (queueConfig is null)
            {
                queueConfig = writeConfiguration;
            }
            else
            {
                _destination.Infrastructure?.Apply(queueConfig);
            }

            await ownQueue.EnsureQueueAndErrorQueueExistAndAllAttributesAreUpdatedAsync(queueConfig, tags, cancellationToken).ConfigureAwait(false);
        }

        // Publications sharing a queue (a CloudEvents registration's T and CloudEvent<T>) create it once.
        var (sharedQueue, ensureQueue) = SharedStartup is null
            ? (ownQueue, EnsureQueueAsync)
            : SharedStartup.GetOrAdd($"queue:{writeConfiguration.QueueName}", ownQueue, EnsureQueueAsync);

        var readMaximumMessageSize = _readMaximumMessageSize
            ? DestinationMaximumMessageSize.CreateStartupTask(
                messageConverter,
                SharedStartup,
                writeConfiguration.QueueName,
                cancellationToken => DestinationMaximumMessageSize.ReadFromQueueAsync(sqsClient, sharedQueue.Uri, cancellationToken))
            : null;

        async Task StartupTask(CancellationToken cancellationToken)
        {
            await ensureQueue(cancellationToken).ConfigureAwait(false);

            if (readMaximumMessageSize is not null)
            {
                await readMaximumMessageSize(cancellationToken).ConfigureAwait(false);
            }

            eventPublisher.QueueUrl = sharedQueue.Uri;
        }

        bus.AddStartupTask(StartupTask);

        bus.AddMessagePublisher<T>(eventPublisher);

        if (metadataRegistry != null)
        {
            metadataRegistry.SetRegion(region);
            metadataRegistry.AddPublication(new PublicationMetadata(
                MessagingDestinationKind.SqsQueue,
                writeConfiguration.QueueName,
                isDynamic: false,
                [new MessageTypeMetadata(typeof(T), subject, serializer)],
                usesQueueEnvelope: !isRawMessage));
        }

        logger.LogInformation(
            "Created SQS publisher for message type '{MessageType}' on queue '{QueueName}'.",
            typeof(T),
            writeConfiguration.QueueName);
    }

    private void ConfigureForAddress(
        JustSayingBus bus,
        IAwsClientFactoryProxy proxy,
        ILoggerFactory loggerFactory,
        ILogger logger,
        Messaging.Compression.MessageCompressionRegistry compressionRegistry,
        PublishCompressionOptions compressionOptions,
        string subject,
        IMessageBodySerializer<T> serializer,
        bool isRawMessage,
        MessagingMetadataRegistry metadataRegistry)
    {
        if (QueueName is not null)
        {
            throw new InvalidOperationException(
                $"A queue addressed by URL or ARN cannot also be named; remove the {nameof(WithQueueName)} call.");
        }

        var queueAddress = _destination.Address;
        var regionName = string.Equals(queueAddress.RegionName, "unknown", StringComparison.OrdinalIgnoreCase)
                         && !string.IsNullOrEmpty(bus.Config.Region)
            ? bus.Config.Region
            : queueAddress.RegionName;
        var sqsClient = proxy.GetAwsClientFactory().GetSqsClient(RegionEndpoint.GetBySystemName(regionName));

        if (_shouldCheckQueueExistence)
        {
            var queue = new QueueAddressQueue(queueAddress, sqsClient);

            async Task CheckExistsAsync(CancellationToken cancellationToken)
            {
                if (!await queue.ExistsAsync(cancellationToken).ConfigureAwait(false))
                {
                    throw new InvalidOperationException(
                        $"SQS queue '{queue.QueueName}' with URL '{queue.Uri}' does not exist.");
                }
            }

            // Publications sharing the queue (a CloudEvents registration's T and CloudEvent<T>) check it once.
            bus.AddStartupTask(SharedStartup is null
                ? CheckExistsAsync
                : SharedStartup.GetOrAdd($"queue-exists:{queueAddress.QueueUrl.AbsoluteUri}", queue, CheckExistsAsync).Startup);
        }

        var messageConverter = CreateMessageConverter(serializer, compressionRegistry, compressionOptions, subject, isRawMessage);

        if (_readMaximumMessageSize)
        {
            bus.AddStartupTask(DestinationMaximumMessageSize.CreateStartupTask(
                messageConverter,
                SharedStartup,
                queueAddress.QueueUrl.AbsoluteUri,
                cancellationToken => DestinationMaximumMessageSize.ReadFromQueueAsync(sqsClient, queueAddress.QueueUrl, cancellationToken)));
        }

        var eventPublisher = new SqsMessagePublisher(
            queueAddress.QueueUrl,
            sqsClient,
            messageConverter,
            loggerFactory,
            bus.MessageMetadataProvider)
        {
            MessageResponseLogger = bus.Config.MessageResponseLogger,
            MessageBatchResponseLogger = bus.PublishBatchConfiguration?.MessageBatchResponseLogger
        };

        bus.AddMessagePublisher<T>(eventPublisher);

        if (metadataRegistry != null)
        {
            // The queue's region comes from its address and may differ from the bus's configured
            // region, so it is captured on the publication rather than as the registry default.
            metadataRegistry.AddPublication(new PublicationMetadata(
                MessagingDestinationKind.SqsQueue,
                queueAddress.QueueUrl.Segments[queueAddress.QueueUrl.Segments.Length - 1].TrimEnd('/'),
                isDynamic: false,
                [new MessageTypeMetadata(typeof(T), subject, serializer)],
                queueAddress.RegionName,
                usesQueueEnvelope: !isRawMessage));
        }

        logger.LogInformation(
            "Created SQS queue publisher on queue URL '{QueueName}' for message type '{MessageType}'",
            queueAddress.QueueUrl,
            typeof(T));
    }

    private OutboundMessageConverter CreateMessageConverter(
        IMessageBodySerializer<T> serializer,
        Messaging.Compression.MessageCompressionRegistry compressionRegistry,
        PublishCompressionOptions compressionOptions,
        string subject,
        bool isRawMessage)
        => new(
            PublishDestinationType.Queue,
            serializer.Erase(),
            compressionRegistry,
            compressionOptions,
            subject,
            isRawMessage,
            MaximumMessageSize ?? JustSayingConstants.DefaultSqsMaximumMessageSize);
}
