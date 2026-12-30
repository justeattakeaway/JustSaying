using JustSaying.Messaging;
using JustSaying.Messaging.MessageSerialization;

namespace JustSaying.AwsTools.MessageHandling;

/// <summary>
/// A message in a batch, along with what it was converted to for publishing.
/// </summary>
internal readonly struct OutboundBatchEntry(object message, OutboundMessage outbound)
{
    public object Message { get; } = message;

    public OutboundMessage Outbound { get; } = outbound;

    /// <summary>
    /// Converts messages for publishing, and packs them into batches that a single request can carry.
    /// </summary>
    /// <remarks>
    /// Every message is converted before this returns, so that a message which cannot be published (one that is
    /// too large, say) fails before any of the others have gone out.
    /// </remarks>
    /// <param name="converter">The converter to use.</param>
    /// <param name="messages">The messages to publish.</param>
    /// <param name="metadata">The optional message batch metadata.</param>
    /// <param name="maximumCount">The maximum number of messages the destination accepts in a request.</param>
    /// <param name="maximumSize">The maximum combined size, in bytes, the destination accepts in a request.</param>
    /// <param name="cancellationToken">The cancellation token to use.</param>
    public static async Task<List<List<OutboundBatchEntry>>> ConvertAndPackAsync(
        IOutboundMessageConverter converter,
        IReadOnlyCollection<object> messages,
        PublishBatchMetadata metadata,
        int maximumCount,
        int maximumSize,
        CancellationToken cancellationToken)
    {
        var entries = new List<OutboundBatchEntry>(messages.Count);

        foreach (var message in messages)
        {
            var outbound = await converter.ConvertToOutboundMessageAsync(message, metadata, cancellationToken).ConfigureAwait(false);
            entries.Add(new OutboundBatchEntry(message, outbound));
        }

        return MessagePayloadSize.Pack(
            entries,
            static entry => MessagePayloadSize.Calculate(entry.Outbound.Body, entry.Outbound.MessageAttributes),
            Math.Min(metadata?.BatchSize ?? maximumCount, maximumCount),
            maximumSize);
    }
}
