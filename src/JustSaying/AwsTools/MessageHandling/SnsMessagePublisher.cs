using System.Diagnostics;
using Amazon.Runtime;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using JustSaying.Extensions;
using JustSaying.Messaging;
using JustSaying.Messaging.Interrogation;
using JustSaying.Messaging.Monitoring;
using JustSaying.Models;
using Microsoft.Extensions.Logging;
using MessageAttributeValue = Amazon.SimpleNotificationService.Model.MessageAttributeValue;

namespace JustSaying.AwsTools.MessageHandling;

internal sealed class SnsMessagePublisher(
    IAmazonSimpleNotificationService client,
    IOutboundMessageConverter messageConverter,
    ILoggerFactory loggerFactory,
    Func<Exception, object, bool> handleException,
    Func<Exception, IReadOnlyCollection<object>, bool> handleBatchException,
    IMessageMetadataProvider metadataProvider = null) : IMessagePublisher, IMessageBatchPublisher, IPreparedBatchPublisher, IInterrogable
{
    private readonly IOutboundMessageConverter _messageConverter = messageConverter;
    private readonly Func<Exception, object, bool> _handleException = handleException;
    private readonly Func<Exception, IReadOnlyCollection<object>, bool> _handleBatchException = handleBatchException;
    private readonly IAmazonSimpleNotificationService _client = client;
    private readonly IMessageMetadataProvider _metadataProvider = metadataProvider ?? DefaultMessageMetadataProvider.Instance;
    private readonly ILogger _logger = loggerFactory.CreateLogger("JustSaying.Publish");
    public Action<MessageResponse, object> MessageResponseLogger { get; set; }
    public Action<MessageBatchResponse, IReadOnlyCollection<object>> MessageBatchResponseLogger { get; set; }
    public string Arn { get; internal set; }

    public SnsMessagePublisher(
        string topicArn,
        IAmazonSimpleNotificationService client,
        IOutboundMessageConverter messageConverter,
        ILoggerFactory loggerFactory,
        Func<Exception, object, bool> handleException,
        Func<Exception, IReadOnlyCollection<object>, bool> handleBatchException,
        IMessageMetadataProvider metadataProvider = null)
        : this(client, messageConverter, loggerFactory, handleException, handleBatchException, metadataProvider)
    {
        Arn = topicArn;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task PublishAsync<TMessage>(TMessage message, CancellationToken cancellationToken) where TMessage : class
        => PublishAsync(message, null, cancellationToken);

    public Task PublishAsync<TMessage>(TMessage message, PublishMetadata metadata, CancellationToken cancellationToken) where TMessage : class
        => PublishObjectAsync(message, metadata, cancellationToken);

    private async Task PublishObjectAsync(object message, PublishMetadata metadata, CancellationToken cancellationToken)
    {
        var request = await BuildPublishRequestAsync(message, metadata);

        Activity.Current?.SetTag("messaging.system", "aws_sns");
        Activity.Current?.SetTag("messaging.destination.name", request.TopicArn);

        PublishResponse response = null;
        try
        {
            response = await _client.PublishAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonServiceException ex)
        {
            if (!ClientExceptionHandler(ex, message))
            {
                throw new PublishException(
                    $"Failed to publish message to SNS. Topic ARN: '{request.TopicArn}', Subject: '{request.Subject}', Message: '{request.Message}'.",
                    ex);
            }
        }

        using (_logger.BeginScope(new Dictionary<string, object> { ["AwsRequestId"] = response?.MessageId }))
        {
            _logger.LogInformation(
                "Published message {MessageId} of type {MessageType} to {DestinationType} '{MessageDestination}'.",
                MessageIdentity.GetId(message, _metadataProvider),
                message.GetType().ToReadableFullName(),
                "Topic",
                request.TopicArn);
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

    private bool ClientExceptionHandler(Exception ex, object message) => _handleException?.Invoke(ex, message) ?? false;

    private async Task<PublishRequest> BuildPublishRequestAsync(object message, PublishMetadata metadata)
    {
        var (messageToSend, attributes, subject) = await _messageConverter.ConvertToOutboundMessageAsync(message, metadata);

        var request = new PublishRequest
        {
            TopicArn = Arn,
            Subject = subject,
            Message = messageToSend,
        };

        AddMessageAttributes(request, attributes);

        return request;
    }

    private static void AddMessageAttributes(PublishRequest request, Dictionary<string, Messaging.MessageAttributeValue> attributes)
    {
        if (attributes == null || attributes.Count == 0)
        {
            return;
        }

        request.MessageAttributes ??= [];
        foreach (var attribute in attributes)
        {
            request.MessageAttributes.Add(attribute.Key, BuildMessageAttributeValue(attribute.Value));
        }
    }

    private static void AddMessageAttributes(PublishBatchRequestEntry request, Dictionary<string, Messaging.MessageAttributeValue> attributes)
    {
        if (attributes == null || attributes.Count == 0)
        {
            return;
        }

        request.MessageAttributes ??= [];
        foreach (var attribute in attributes)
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
        return new InterrogationResult(new { Arn });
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
        Activity.Current?.SetTag("messaging.system", "aws_sns");
        Activity.Current?.SetTag("messaging.destination.name", Arn);

        // SNS validates the combined size of every entry in the batch against the topic's
        // MaximumMessageSize, so the batch has to be packed by size as well as by count.
        var batches = await OutboundBatchEntry.ConvertAndPackAsync(
            _messageConverter,
            messages,
            metadata,
            JustSayingConstants.MaximumSnsBatchSize,
            _messageConverter.MaximumMessageSize,
            cancellationToken).ConfigureAwait(false);

        return batches.ConvertAll(batch => new PreparedBatch(Arn, batch.Count, token => SendBatchAsync(batch, token)));
    }

    private async Task SendBatchAsync(List<OutboundBatchEntry> batch, CancellationToken cancellationToken)
    {
        object[] chunk = [.. batch.Select(static entry => entry.Message)];

        // The request is built for each attempt, rather than once when the batch was prepared, as a binary
        // attribute is sent as a stream that should not be relied on to be readable a second time.
        var request = BuildPublishBatchRequest(batch);

        PublishBatchResponse response = null;
        try
        {
            response = await _client.PublishBatchAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonServiceException ex)
        {
            _logger.LogWarning(ex, "Failed to publish batch of messages to SNS topic {TopicArn}.", request.TopicArn);

            if (!ClientExceptionHandler(ex, chunk))
            {
                throw new PublishBatchException($"Failed to publish batch of messages to SNS. Topic ARN: '{request.TopicArn}'.", ex);
            }
        }

        if (response is not null)
        {
            using var scope = _logger.BeginScope(new Dictionary<string, string> { ["AwsRequestId"] = response.ResponseMetadata?.RequestId });

            if (response.Successful is not null && response.Successful.Count > 0 && _logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation(
                    "Published batch of {MessageCount} to {DestinationType} '{MessageDestination}'.",
                    response.Successful.Count,
                    "Topic",
                    request.TopicArn);

                foreach (var entry in response.Successful)
                {
                    var message = MessageIdentity.GetBatchEntryMessage(chunk, entry.Id);
                    _logger.LogInformation(
                        "Published message {MessageId} of type {MessageType} to {DestinationType} '{MessageDestination}'.",
                        MessageIdentity.GetBatchEntryMessageLogId(chunk, entry.Id, _metadataProvider),
                        message?.GetType().ToReadableFullName(),
                        "Topic",
                        request.TopicArn);
                }
            }

            if (response.Failed is not null && response.Failed.Count > 0 && _logger.IsEnabled(LogLevel.Error))
            {
                _logger.LogError(
                    "Failed to publish batch of {MessageCount} to {DestinationType} '{MessageDestination}'.",
                    response.Failed.Count,
                    "Topic",
                    request.TopicArn);

                foreach (var entry in response.Failed)
                {
                    _logger.LogError(
                        "Failed to publish message {MessageId} (batch entry {BatchEntryId}) to {DestinationType} '{MessageDestination}' with error code: {ErrorCode} is error on BatchAPI: {IsBatchAPIError}.",
                        MessageIdentity.GetBatchEntryMessageLogId(chunk, entry.Id, _metadataProvider),
                        entry.Id,
                        "Topic",
                        request.TopicArn,
                        entry.Code,
                        entry.SenderFault);
                }
            }
        }

        if (MessageBatchResponseLogger is not null)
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

    private bool ClientExceptionHandler(Exception ex, IReadOnlyCollection<object> messages)
        => _handleBatchException?.Invoke(ex, messages) ?? false;

    private PublishBatchRequest BuildPublishBatchRequest(List<OutboundBatchEntry> batch)
    {
        var entries = new List<PublishBatchRequestEntry>(batch.Count);

        for (int i = 0; i < batch.Count; i++)
        {
            var (messageToSend, attributes, subject) = batch[i].Outbound;

            PublishBatchRequestEntry request = new()
            {
                Id = MessageIdentity.GetBatchEntryId(i),
                Subject = subject,
                Message = messageToSend,
            };

            AddMessageAttributes(request, attributes);

            entries.Add(request);
        }

        return new PublishBatchRequest
        {
            TopicArn = Arn,
            PublishBatchRequestEntries = entries,
        };
    }
}
