---
---

# Compression

Message compression reduces the size of message bodies before publishing, lowering AWS costs and improving throughput. JustSaying supports Gzip compression with Base64 encoding.

## Message size limits

SNS and SQS both support messages of up to 1 MiB, but SNS only does so for a topic that opts in:

| Destination | Maximum message size |
| --- | --- |
| SNS topic | 256 KiB, unless its `MaximumMessageSize` attribute is raised, to at most 1 MiB |
| SQS queue | 1 MiB, unless its `MaximumMessageSize` attribute is lowered |

The limit covers the message body and its attributes. JustSaying uses the destination's limit to decide when to compress and how to [split batches](../publishing/batch-publishing.md#aws-batch-limits). A message that's still too large after any compression throws a `MessageTooLargeException` without being sent.

### Raising a topic's limit

For a topic JustSaying creates, set the limit on its [destination](/destinations/). JustSaying applies it to the topic on startup:

```csharp
x.WithTopic<LargeDataEvent>(TopicDestination.Named("large-data", t => t
    .WithMaximumMessageSize(1024 * 1024)));
```

A topic with a limit above 256 KiB [only supports](https://docs.aws.amazon.com/sns/latest/dg/large-message-payloads.html) SQS, Lambda and Data Firehose subscriptions, and at most 100 of them.

JustSaying doesn't read the limit of an existing topic unless you [ask it to](#reading-the-limit-from-aws). If a topic you publish to by ARN has been raised, say so on the publication, or JustSaying assumes 256 KiB:

```csharp
x.WithTopicArn<LargeDataEvent>(topicArn, cfg => cfg.WithMaximumMessageSize(1024 * 1024));
```

### Queues with a lower limit

Queues created by JustSaying accept 1 MiB, but some infrastructure tooling sets a lower limit: Terraform's `max_message_size` defaults to 256 KiB, for example. Describe a queue like that on the publication. This doesn't change the queue, whether it's owned or existing:

```csharp
x.WithQueueArn<LargeDataEvent>(queueArn, cfg => cfg.WithMaximumMessageSize(256 * 1024));
```

### Reading the limit from AWS

If someone else manages the topic or queue, JustSaying can read its limit instead of you repeating it:

```csharp
x.WithTopicArn<LargeDataEvent>(topicArn, cfg => cfg.WithMaximumMessageSizeFromTopic());
x.WithQueueArn<ProcessDataCommand>(queueArn, cfg => cfg.WithMaximumMessageSizeFromQueue());
```

* It needs the `sns:GetTopicAttributes` or `sqs:GetQueueAttributes` [permission](../aws-iam.md#message-size-limit-permissions). Startup fails if the limit can't be read.
* The limit is read once, on startup, so restart the application to pick up a change. With [`WithTopicAddress`](./dynamic-topics.md#topics-addressed-by-arn), each topic's limit is read when a message is first published to it, and it's the publish that fails if it can't be read.
* `WithMaximumMessageSizeFromTopic` is only for a topic addressed by ARN. `WithMaximumMessageSizeFromQueue` works for any queue.

## Why Compress Messages

Compress messages when:
- Message bodies frequently exceed 100KB
- You want to reduce AWS SNS/SQS costs
- Network bandwidth is a concern
- You're approaching the destination's [message size limit](#message-size-limits)

## Configuration

Configure compression using `WithCompression` on topic or queue publications:

```csharp
services.AddJustSaying(config =>
{
    config.Messaging(x => x.WithRegion("us-east-1"));

    config.Publications(x =>
    {
        x.WithTopic<LargeDataEvent>(cfg =>
        {
            cfg.WithCompression(new PublishCompressionOptions
            {
                CompressionEncoding = ContentEncodings.GzipBase64,
                MessageLengthThreshold = 100_000 // Compress if > 100KB
            });
        });
    });
});
```

[CloudEvents](/cloudevents/) publications are never compressed, because consumers that don't use JustSaying couldn't read them. Configuring compression on one throws when the bus is built.

## Compression Options

### CompressionEncoding

Specifies the compression algorithm. Currently, only `ContentEncodings.GzipBase64` is supported:

```csharp
cfg.WithCompression(new PublishCompressionOptions
{
    CompressionEncoding = ContentEncodings.GzipBase64
});
```

This uses Gzip compression with Base64 encoding for safe transport through SNS/SQS.

### MessageLengthThreshold

Specifies the minimum message size \(in bytes\) before compression is applied. Messages smaller than this threshold are not compressed.

```csharp
cfg.WithCompression(new PublishCompressionOptions
{
    CompressionEncoding = ContentEncodings.GzipBase64,
    MessageLengthThreshold = 50_000 // Only compress messages > 50KB
});
```

By default the threshold is 2 KiB below the destination's [limit](#message-size-limits): 254 KiB for a topic with the default limit, and 1,022 KiB for a queue or a topic raised to 1 MiB. So default compression options can be shared by topics and queues.

**Recommended Thresholds**:
- `50_000` (50KB) - Aggressive compression for cost savings
- `100_000` (100KB) - Balanced approach for large messages
- Not set - Only compress messages that are close to the limit

The threshold only decides when compressing is worthwhile. A message that's too large for the destination is compressed even if it's below the threshold, and a message that compressing would make larger is sent uncompressed.

## How It Works

1. **Publisher**: JustSaying compresses the message body if the message reaches the threshold or is too large for the destination, and compressing makes it smaller
2. **Message Attributes**: A `Content-Encoding` attribute is added indicating the compression type
3. **Subscriber**: JustSaying automatically detects the compression and decompresses the message
4. **Transparency**: Handlers receive the decompressed message automatically

## Complete Example

### Publisher Configuration

```csharp
config.Publications(x =>
{
    x.WithTopic<OrderDetailsEvent>(cfg =>
    {
        cfg.WithCompression(new PublishCompressionOptions
        {
            CompressionEncoding = ContentEncodings.GzipBase64,
            MessageLengthThreshold = 100_000
        });
    });
});
```

### Subscriber Configuration

Subscribers automatically decompress messages - no configuration needed:

```csharp
config.Subscriptions(x =>
{
    x.ForTopic<OrderDetailsEvent>();
});

services.AddJustSayingHandler<OrderDetailsEvent, OrderDetailsEventHandler>();
```

### Handler

Handlers receive the decompressed message:

```csharp
public class OrderDetailsEventHandler : IHandlerAsync<OrderDetailsEvent>
{
    public Task<bool> Handle(OrderDetailsEvent message)
    {
        // Message is automatically decompressed
        Console.WriteLine($"Received order: {message.OrderId}");
        return Task.FromResult(true);
    }
}
```

## Performance Considerations

### Benefits

- **Reduced AWS Costs**: Smaller messages mean lower data transfer and storage costs
- **Higher Throughput**: More messages can fit within AWS limits
- **Avoid Size Limits**: Compress large messages to stay under the destination's limit

### Trade-offs

- **CPU Overhead**: Compression and decompression require CPU time
- **Latency**: Additional processing time for compression/decompression
- **Complexity**: Debugging compressed messages is more difficult

## When to Use Compression

### Good Use Cases

- Large JSON payloads with repeated data
- Messages with text or structured data that compresses well
- High-volume scenarios where cost savings matter
- Messages approaching AWS size limits

### Poor Use Cases

- Small messages (less than 10KB) - compression overhead isn't worth it
- Already compressed data (images, videos) - won't compress further
- Low-volume scenarios - cost savings minimal

## Compression Ratios

Typical compression ratios for different message types:

| Message Type | Compression Ratio |
|--------------|-------------------|
| Structured JSON | 60-80% size reduction |
| Repeated data | 70-90% size reduction |
| Random strings | 10-30% size reduction |
| Binary data | Minimal or none |

## Interoperability

JustSaying's compression is transparent to other JustSaying applications. However, non-JustSaying subscribers must:

1. Check for the `Content-Encoding` message attribute
2. Detect `gzip-base64` encoding
3. Base64 decode the message body
4. Gzip decompress the result
5. Parse the JSON message

For interoperability with non-JustSaying systems, consider using uncompressed messages or documenting the compression format.

## Troubleshooting

### "Failed to decompress message"

This error occurs when a compressed message cannot be decompressed. Possible causes:

- Message was corrupted during transmission
- Wrong compression encoding specified
- Message attribute indicating compression is missing

### Messages are compressed unexpectedly

Check your `MessageLengthThreshold` setting. Lower thresholds cause more messages to be compressed.

### Compression not working

Verify:
1. `WithCompression` is configured on the publication
2. Message size reaches `MessageLengthThreshold`, which is close to 1 MiB for a queue if it isn't set
3. Compressing the message makes it smaller, which it may not for a small or already compressed body
4. Both publisher and subscriber are using compatible JustSaying versions

## See Also

- [Publication Settings](../publishing/write-configuration.md) - All publish-time settings
- [Publications Configuration](../publishing/configuration.md) - Basic publication setup
