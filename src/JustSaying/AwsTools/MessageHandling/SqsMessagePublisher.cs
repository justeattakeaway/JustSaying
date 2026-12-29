using System.Diagnostics;
using Amazon.Runtime;
using Amazon.SQS;
using Amazon.SQS.Model;
using JustSaying.Extensions;
using JustSaying.Messaging;
using JustSaying.Messaging.Interrogation;
using JustSaying.Messaging.Monitoring;
using Microsoft.Extensions.Logging;
using MessageAttributeValue = Amazon.SQS.Model.MessageAttributeValue;

namespace JustSaying.AwsTools.MessageHandling;

internal sealed class SqsMessagePublisher(
    IAmazonSQS client,
    OutboundMessageConverter messageConverter,
    ILoggerFactory loggerFactory,
    IMessageMetadataProvider metadataProvider = null) : IMessagePublisher, IMessageBatchPublisher, IPreparedBatchPublisher
{
    private readonly ILogger _logger = loggerFactory.CreateLogger("JustSaying.Publish");
    private readonly IMessageMetadataProvider _metadataProvider = metadataProvider ?? DefaultMessageMetadataProvider.Instance;
    public Action<MessageResponse, object> MessageResponseLogger { get; set; }
    public Action<MessageBatchResponse, IReadOnlyCollection<object>> MessageBatchResponseLogger { get; set; }

    public Uri QueueUrl { get; internal set; }

    public SqsMessagePublisher(
        Uri queueUrl,
        IAmazonSQS client,
        OutboundMessageConverter messageConverter,
        ILoggerFactory loggerFactory,
        IMessageMetadataProvider metadataProvider = null) : this(client, messageConverter, loggerFactory, metadataProvider)
    {
        QueueUrl = queueUrl;
    }

    /// <inheritdoc/>
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc/>
    public Task PublishAsync<TMessage>(TMessage message, CancellationToken cancellationToken) where TMessage : class
        => PublishAsync(message, null, cancellationToken);

    /// <inheritdoc/>
    public Task PublishAsync<TMessage>(TMessage message, PublishMetadata metadata, CancellationToken cancellationToken) where TMessage : class
        => PublishObjectAsync(message, metadata, cancellationToken);

    private async Task PublishObjectAsync(object message, PublishMetadata metadata, CancellationToken cancellationToken)
    {
        EnsureQueueUrl();

        var request = await BuildSendMessageRequestAsync(message, metadata);

        Activity.Current?.SetTag("messaging.system", "aws_sqs");
        Activity.Current?.SetTag("messaging.destination.name", request.QueueUrl);

        SendMessageResponse response;
        try
        {
            response = await client.SendMessageAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonServiceException ex)
        {
            throw new PublishException(
                $"Failed to publish message to SQS. {nameof(request.QueueUrl)}: {request.QueueUrl},{nameof(request.MessageBody)}: {request.MessageBody}",
                ex);
        }

        using (_logger.BeginScope(new Dictionary<string, string> { ["AwsRequestId"] = response?.MessageId }))
        {
            _logger.LogInformation(
                "Published message {MessageId} of type {MessageType} to {DestinationType} '{MessageDestination}'.",
                MessageIdentity.GetId(message, _metadataProvider),
                message.GetType().ToReadableFullName(),
                "Queue",
                request.QueueUrl);
        }

        if (MessageResponseLogger != null)
        {
            var responseData = new MessageResponse
            {
                HttpStatusCode = response?.HttpStatusCode,
                MessageId = response?.MessageId,
                ResponseMetadata = response?.ResponseMetadata
            };
            MessageResponseLogger.Invoke(responseData, message);
        }
    }

    private async Task<SendMessageRequest> BuildSendMessageRequestAsync(object message, PublishMetadata metadata)
    {
        var (messageBody, attributes, _) = await messageConverter.ConvertToOutboundMessageAsync(message, metadata);

        var request = new SendMessageRequest
        {
            MessageBody = messageBody,
            QueueUrl = QueueUrl.AbsoluteUri
        };

        AddMessageAttributes(request, attributes);

        if (metadata?.Delay != null)
        {
            request.DelaySeconds = (int)metadata.Delay.Value.TotalSeconds;
        }

        return request;
    }

    private static void AddMessageAttributes(SendMessageRequest request, Dictionary<string, Messaging.MessageAttributeValue> messageAttributes)
    {
        if (messageAttributes == null || messageAttributes.Count == 0)
        {
            return;
        }

        request.MessageAttributes ??= [];
        foreach (var attribute in messageAttributes)
        {
            request.MessageAttributes.Add(attribute.Key, BuildMessageAttributeValue(attribute.Value));
        }
    }

    private static void AddMessageAttributes(SendMessageBatchRequestEntry request, Dictionary<string, Messaging.MessageAttributeValue> messageAttributes)
    {
        if (messageAttributes == null || messageAttributes.Count == 0)
        {
            return;
        }

        request.MessageAttributes ??= [];
        foreach (var attribute in messageAttributes)
        {
            request.MessageAttributes.Add(attribute.Key, BuildMessageAttributeValue(attribute.Value));
        }
    }

    private static MessageAttributeValue BuildMessageAttributeValue(Messaging.MessageAttributeValue value)
    {
        if (value == null)
        {
            return null;
        }

        var binaryValueStream = value.BinaryValue != null
            ? new MemoryStream([.. value.BinaryValue], false)
            : null;

        return new MessageAttributeValue
        {
            StringValue = value.StringValue,
            BinaryValue = binaryValueStream,
            DataType = value.DataType
        };
    }

    /// <inheritdoc/>
    public InterrogationResult Interrogate()
    {
        return new InterrogationResult(new
        {
            QueueUrl
        });
    }

    /// <inheritdoc/>
    public async Task PublishBatchAsync<TMessage>(IEnumerable<TMessage> messages, PublishBatchMetadata metadata, CancellationToken cancellationToken) where TMessage : class
    {
        var batches = await PrepareBatchAsync(messages.ToList(), metadata, cancellationToken).ConfigureAwait(false);
        await batches.SendAllAsync(batch => batch.SendAsync(cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<PreparedBatch>> PrepareBatchAsync<TMessage>(IReadOnlyCollection<TMessage> messages, PublishBatchMetadata metadata, CancellationToken cancellationToken) where TMessage : class
    {
        EnsureQueueUrl();

        Activity.Current?.SetTag("messaging.system", "aws_sqs");
        Activity.Current?.SetTag("messaging.destination.name", QueueUrl.AbsoluteUri);

        // SQS validates the combined size of every entry in the batch, so the batch has to be packed by
        // size as well as by count. Unlike SNS the budget is fixed: a queue's MaximumMessageSize only
        // limits each message, it does not lower what a batch may add up to.
        var batches = await OutboundBatchEntry.ConvertAndPackAsync(
            messageConverter,
            messages,
            metadata,
            JustSayingConstants.MaximumSqsBatchSize,
            JustSayingConstants.MaximumSqsBatchPayloadSize,
            cancellationToken).ConfigureAwait(false);

        return batches.ConvertAll(batch => new PreparedBatch(QueueUrl.AbsoluteUri, batch.Count, token => SendBatchAsync(batch, metadata, token)));
    }

    private async Task SendBatchAsync(List<OutboundBatchEntry> batch, PublishMetadata metadata, CancellationToken cancellationToken)
    {
        object[] chunk = [.. batch.Select(static entry => entry.Message)];

        // The request is built for each attempt, rather than once when the batch was prepared, as a binary
        // attribute is sent as a stream that should not be relied on to be readable a second time.
        var request = BuildSendMessageBatchRequest(batch, metadata);

        SendMessageBatchResponse response;
        try
        {
            response = await client.SendMessageBatchAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonServiceException ex)
        {
            throw new PublishBatchException(
                $"Failed to publish batch of {chunk.Length} messages to SQS. {nameof(request.QueueUrl)}: {request.QueueUrl}",
                ex);
        }

        if (response != null)
        {
            using var scope = _logger.BeginScope(new Dictionary<string, string> { ["AwsRequestId"] = response.ResponseMetadata?.RequestId });
            if (response.Successful is not null && response.Successful.Count > 0 && _logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation(
                    "Published batch of {MessageCount} to {DestinationType} '{MessageDestination}'.",
                    response.Successful.Count,
                    "Queue",
                    request.QueueUrl);

                foreach (var entry in response.Successful)
                {
                    var message = MessageIdentity.GetBatchEntryMessage(chunk, entry.Id);
                    _logger.LogInformation(
                        "Published message {MessageId} of type {MessageType} to {DestinationType} '{MessageDestination}'.",
                        MessageIdentity.GetBatchEntryMessageLogId(chunk, entry.Id, _metadataProvider),
                        message?.GetType().ToReadableFullName(),
                        "Queue",
                        request.QueueUrl);
                }
            }

            if (response.Failed is not null && response.Failed.Count > 0 && _logger.IsEnabled(LogLevel.Error))
            {
                _logger.LogError(
                    "Failed to publish batch of {MessageCount} to {DestinationType} '{MessageDestination}'.",
                    response.Failed.Count,
                    "Queue",
                    request.QueueUrl);

                foreach (var entry in response.Failed)
                {
                    _logger.LogError(
                        "Failed to publish message {MessageId} (batch entry {BatchEntryId}) to {DestinationType} '{MessageDestination}' with error code: {ErrorCode} is error on BatchAPI: {IsBatchAPIError}.",
                        MessageIdentity.GetBatchEntryMessageLogId(chunk, entry.Id, _metadataProvider),
                        entry.Id,
                        "Queue",
                        request.QueueUrl,
                        entry.Code,
                        entry.SenderFault);
                }
            }
        }

        if (MessageBatchResponseLogger != null)
        {
            var responseData = new MessageBatchResponse
            {
                SuccessfulMessageIds = response?.Successful?.Select(x => x.MessageId).ToArray(),
                FailedMessageIds = response?.Failed?.Select(x => MessageIdentity.GetBatchEntryMessageId(chunk, x.Id, _metadataProvider)).ToArray(),
                ResponseMetadata = response?.ResponseMetadata,
                HttpStatusCode = response?.HttpStatusCode,
            };

            MessageBatchResponseLogger(responseData, chunk);
        }
    }

    private SendMessageBatchRequest BuildSendMessageBatchRequest(List<OutboundBatchEntry> batch, PublishMetadata metadata)
    {
        var entries = new List<SendMessageBatchRequestEntry>(batch.Count);
        int? delaySeconds = metadata?.Delay is { } delay ? (int)delay.TotalSeconds : null;

        for (int i = 0; i < batch.Count; i++)
        {
            var (messageBody, attributes, _) = batch[i].Outbound;

            var entry = new SendMessageBatchRequestEntry
            {
                Id = MessageIdentity.GetBatchEntryId(i),
                MessageBody = messageBody
            };

            AddMessageAttributes(entry, attributes);

            if (delaySeconds is { } value)
            {
                entry.DelaySeconds = value;
            }

            entries.Add(entry);
        }

        return new SendMessageBatchRequest
        {
            QueueUrl = QueueUrl.AbsoluteUri,
            Entries = entries,
        };
    }

    private void EnsureQueueUrl()
    {
        if (QueueUrl is null)
        {
            throw new PublishException($"Queue URL was null. Perhaps you need to call the ${nameof(IMessagePublisher.StartAsync)} method on the ${nameof(IMessagePublisher)} before publishing.");
        }
    }
}
