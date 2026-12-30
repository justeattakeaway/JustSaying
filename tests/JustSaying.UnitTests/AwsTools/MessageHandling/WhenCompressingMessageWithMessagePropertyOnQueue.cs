using System.Text.Json.Nodes;
using JustSaying.AwsTools;
using JustSaying.AwsTools.MessageHandling;
using JustSaying.Messaging;
using JustSaying.Messaging.Compression;
using JustSaying.Messaging.MessageSerialization;
using JustSaying.Models;
using SqsMessage = Amazon.SQS.Model.Message;
using SqsMessageAttributeValue = Amazon.SQS.Model.MessageAttributeValue;

namespace JustSaying.UnitTests.AwsTools.MessageHandling;

public class WhenCompressingMessageWithMessagePropertyOnQueue
{
    private const string Subject = "TestSubject";

    private readonly MessageCompressionRegistry _compressionRegistry = new([new GzipMessageBodyCompression()]);

    private static readonly PublishCompressionOptions CompressionOptions = new()
    {
        CompressionEncoding = ContentEncodings.GzipBase64,
        MessageLengthThreshold = 10
    };

    [Test]
    public async Task StringMessagePropertyIsNotStrippedBeforeCompression()
    {
        // Arrange
        var serializer = new SystemTextJsonMessageBodySerializer<AlertNotification>(SystemTextJsonMessageBodySerializer.DefaultJsonSerializerOptions);
        var original = new AlertNotification { Message = string.Join(" ", Enumerable.Repeat("Disk is almost full", 50)), Code = 507 };
        var outboundConverter = new OutboundMessageConverter(PublishDestinationType.Queue, serializer.Erase(), _compressionRegistry, CompressionOptions, Subject, false, JustSayingConstants.DefaultSqsMaximumMessageSize);

        // Act
        var outbound = await outboundConverter.ConvertToOutboundMessageAsync(original, new PublishMetadata());

        // Assert
        outbound.MessageAttributes[MessageAttributeKeys.ContentEncoding].StringValue.ShouldBe(ContentEncodings.GzipBase64);

        var envelope = JsonNode.Parse(outbound.Body).ShouldBeOfType<JsonObject>();
        envelope["Subject"]!.GetValue<string>().ShouldBe(Subject);

        var decompressed = new GzipMessageBodyCompression().Decompress(envelope["Message"]!.GetValue<string>());
        decompressed.ShouldBe(serializer.Serialize(original));

        var roundTripped = await RoundTripAsync(outbound, serializer.Erase());
        var result = roundTripped.ShouldBeOfType<AlertNotification>();
        result.Id.ShouldBe(original.Id);
        result.Message.ShouldBe(original.Message);
        result.Code.ShouldBe(original.Code);
    }

    [Test]
    public async Task NonStringMessagePropertyDoesNotThrowAndRoundTrips()
    {
        // Arrange
        var serializer = new SystemTextJsonMessageBodySerializer<StructuredAlertNotification>(SystemTextJsonMessageBodySerializer.DefaultJsonSerializerOptions);
        var original = new StructuredAlertNotification
        {
            Message = new AlertDetail { Text = string.Join(" ", Enumerable.Repeat("CPU throttled", 50)), Severity = 3 },
            Code = 429
        };
        var outboundConverter = new OutboundMessageConverter(PublishDestinationType.Queue, serializer.Erase(), _compressionRegistry, CompressionOptions, Subject, false, JustSayingConstants.DefaultSqsMaximumMessageSize);

        // Act
        var outbound = await outboundConverter.ConvertToOutboundMessageAsync(original, new PublishMetadata());

        // Assert
        outbound.MessageAttributes[MessageAttributeKeys.ContentEncoding].StringValue.ShouldBe(ContentEncodings.GzipBase64);

        var roundTripped = await RoundTripAsync(outbound, serializer.Erase());
        var result = roundTripped.ShouldBeOfType<StructuredAlertNotification>();
        result.Id.ShouldBe(original.Id);
        result.Code.ShouldBe(original.Code);
        result.Message.ShouldNotBeNull();
        result.Message.Text.ShouldBe(original.Message.Text);
        result.Message.Severity.ShouldBe(original.Message.Severity);
    }

    private async Task<object> RoundTripAsync(OutboundMessage outbound, IMessageBodySerializer serializer)
    {
        var sqsMessage = new SqsMessage
        {
            Body = outbound.Body,
            MessageAttributes = outbound.MessageAttributes.ToDictionary(
                kvp => kvp.Key,
                kvp => new SqsMessageAttributeValue
                {
                    DataType = kvp.Value.DataType,
                    StringValue = kvp.Value.StringValue,
                })
        };

        var inboundConverter = new InboundMessageConverter(serializer, _compressionRegistry, false);
        var inbound = await inboundConverter.ConvertToInboundMessageAsync(sqsMessage);
        return inbound.Message;
    }

    public class AlertNotification : Message
    {
        public string Message { get; set; }

        public int Code { get; set; }
    }

    public class StructuredAlertNotification : Message
    {
        public AlertDetail Message { get; set; }

        public int Code { get; set; }
    }

    public class AlertDetail
    {
        public string Text { get; set; }

        public int Severity { get; set; }
    }
}
