using System.Diagnostics;
using System.Text.Json.Nodes;
using JustSaying.AwsTools;
using JustSaying.AwsTools.MessageHandling;
using JustSaying.Extensions;
using JustSaying.Messaging.Compression;
using JustSaying.Messaging.MessageSerialization;

namespace JustSaying.Messaging;

internal sealed class OutboundMessageConverter : IOutboundMessageConverter
{
    private readonly PublishDestinationType _destinationType;
    private readonly IMessageBodySerializer _bodySerializer;
    private readonly MessageCompressionRegistry _compressionRegistry;
    private readonly PublishCompressionOptions _compressionOptions;
    private readonly string _subject;
    private readonly bool _isRawMessage;
    private bool _isMaximumMessageSizeOfDestination;

    public OutboundMessageConverter(
        PublishDestinationType destinationType,
        IMessageBodySerializer bodySerializer,
        MessageCompressionRegistry compressionRegistry,
        PublishCompressionOptions compressionOptions,
        string subject,
        bool isRawMessage,
        int maximumMessageSize)
    {
        _destinationType = destinationType;
        _bodySerializer = bodySerializer;
        _compressionRegistry = compressionRegistry;
        _compressionOptions = compressionOptions;
        _subject = subject;
        _isRawMessage = isRawMessage;
        MaximumMessageSize = maximumMessageSize;
    }

    /// <inheritdoc />
    public int MaximumMessageSize { get; private set; }

    /// <summary>
    /// Replaces the configured maximum message size with the one read from the destination. This must be called
    /// before any messages are converted.
    /// </summary>
    /// <param name="maximumMessageSize">The maximum size, in bytes, of a message the destination will accept.</param>
    public void UseMaximumMessageSizeOfDestination(int maximumMessageSize)
    {
        MaximumMessageSize = maximumMessageSize;
        _isMaximumMessageSizeOfDestination = true;
    }

    public ValueTask<OutboundMessage> ConvertToOutboundMessageAsync(object message, PublishMetadata publishMetadata, CancellationToken cancellationToken = default)
    {
        var serializedBody = _bodySerializer.Serialize(message);

        Dictionary<string, MessageAttributeValue> attributeValues = new();
        AddMessageAttributes(attributeValues, publishMetadata);
        InjectTraceContext(attributeValues);

        var messageBody = ApplyEnvelope(serializedBody);
        var messageSize = MessagePayloadSize.Calculate(messageBody, attributeValues);

        if (ShouldCompress(messageSize))
        {
            var compressionEncoding = _compressionOptions.CompressionEncoding;
            var compression = _compressionRegistry.GetCompression(compressionEncoding)
                ?? throw new InvalidOperationException($"No compression algorithm registered for encoding '{compressionEncoding}'.");

            var compressedAttributes = new Dictionary<string, MessageAttributeValue>(attributeValues)
            {
                [MessageAttributeKeys.ContentEncoding] = new() { DataType = "String", StringValue = compressionEncoding }
            };

            var compressedBody = ApplyEnvelope(compression.Compress(serializedBody));
            var compressedSize = MessagePayloadSize.Calculate(compressedBody, compressedAttributes);

            // Compression is not guaranteed to be a win. Base64 alone adds about a third, so an
            // incompressible payload comes out larger than it went in.
            if (compressedSize < messageSize)
            {
                messageBody = compressedBody;
                messageSize = compressedSize;
                attributeValues = compressedAttributes;
            }
        }

        if (messageSize > MaximumMessageSize)
        {
            throw new MessageTooLargeException(DescribeOversizedMessage(message, messageSize))
            {
                MessageSize = messageSize,
                MaximumMessageSize = MaximumMessageSize
            };
        }

        return new ValueTask<OutboundMessage>(new OutboundMessage(messageBody, attributeValues, _subject));
    }

    private string DescribeOversizedMessage(object message, int messageSize)
    {
        var description = $"The message of type '{message.GetType().ToReadableFullName()}' is {messageSize} bytes, which exceeds the maximum of {MaximumMessageSize} bytes";

        if (_isMaximumMessageSizeOfDestination)
        {
            return $"{description} read from the {(_destinationType == PublishDestinationType.Queue ? "queue" : "topic")}. If it has been raised since, restart the application to read it again.";
        }

        if (_destinationType == PublishDestinationType.Queue)
        {
            return $"{description} for the queue.";
        }

        // Unless configured, a topic is assumed to have the default limit, so say how to correct that.
        return MaximumMessageSize < JustSayingConstants.MaximumSnsMessageSize
            ? $"{description} for the topic. If the topic accepts larger messages, or should, configure its limit using WithMaximumMessageSize."
            : $"{description} for the topic.";
    }

    /// <summary>
    /// Wraps a message body in the JustSaying envelope, where the destination requires one.
    /// </summary>
    /// <param name="body">The message body to wrap.</param>
    private string ApplyEnvelope(string body)
    {
        if (_destinationType != PublishDestinationType.Queue || _isRawMessage)
        {
            return body;
        }

        return new JsonObject
        {
            ["Message"] = body,
            ["Subject"] = _subject
        }.ToJsonString();
    }

    /// <summary>
    /// Determines whether a message of the given size should be compressed.
    /// </summary>
    /// <param name="messageSize">The size of the message, in bytes.</param>
    private bool ShouldCompress(int messageSize)
    {
        if (_compressionOptions?.CompressionEncoding is null || _compressionRegistry is null)
        {
            return false;
        }

        // The threshold says when compressing is worthwhile, but a message that will not fit has to be
        // compressed regardless, which matters when the threshold has been set above the destination's limit.
        return messageSize > MaximumMessageSize ||
               messageSize >= _compressionOptions.GetThresholdFor(MaximumMessageSize);
    }

    private static void InjectTraceContext(Dictionary<string, MessageAttributeValue> attributes)
    {
        var activity = Activity.Current;
        if (activity is null)
        {
            return;
        }

        // Always produce a valid W3C traceparent, regardless of the runtime's default IdFormat.
        // activity.Id is only W3C-formatted when the OTel SDK has set Activity.DefaultIdFormat = W3C,
        // which is not guaranteed (e.g. metrics-only setup). Constructing it explicitly is always safe.
        var flags = activity.ActivityTraceFlags.HasFlag(ActivityTraceFlags.Recorded) ? "01" : "00";
        var traceparent = activity.IdFormat == ActivityIdFormat.W3C
            ? activity.Id
            : $"00-{activity.TraceId}-{activity.SpanId}-{flags}";

        attributes[MessageAttributeKeys.TraceParent] = new MessageAttributeValue
        {
            DataType = "String",
            StringValue = traceparent
        };

        if (!string.IsNullOrEmpty(activity.TraceStateString))
        {
            attributes[MessageAttributeKeys.TraceState] = new MessageAttributeValue
            {
                DataType = "String",
                StringValue = activity.TraceStateString
            };
        }
    }

    private static void AddMessageAttributes(Dictionary<string, MessageAttributeValue> requestMessageAttributes, PublishMetadata metadata)
    {
        if (metadata?.MessageAttributes == null || metadata.MessageAttributes.Count == 0)
        {
            return;
        }

        foreach (var attribute in metadata.MessageAttributes)
        {
            requestMessageAttributes.Add(attribute.Key, attribute.Value);
        }
    }
}
