using JustSaying.AwsTools;
using JustSaying.Extensions;

namespace JustSaying.Messaging;

internal static class PreparedBatchExtensions
{
    // Bounds how many topics a batch published through a dynamic topic publication sends to at once.
    private const int MaximumConcurrentDestinations = 10;

    /// <summary>
    /// Prepares the requests needed to publish a batch of messages, without sending anything.
    /// </summary>
    /// <param name="publisher">The publisher to use.</param>
    /// <param name="messages">The message(s) to publish.</param>
    /// <param name="metadata">The optional message batch metadata.</param>
    /// <param name="cancellationToken">The cancellation token to use.</param>
    /// <returns>
    /// The requests to make, each of which can be sent, and sent again, independently of the others.
    /// </returns>
    public static async Task<IReadOnlyList<PreparedBatch>> PrepareAsync<TMessage>(
        this IMessageBatchPublisher publisher,
        IReadOnlyCollection<TMessage> messages,
        PublishBatchMetadata metadata,
        CancellationToken cancellationToken) where TMessage : class
    {
        if (publisher is IPreparedBatchPublisher preparedPublisher)
        {
            return await preparedPublisher.PrepareBatchAsync(messages, metadata, cancellationToken).ConfigureAwait(false);
        }

        // A publisher that cannot say what requests it will make is handed the messages a chunk at a time,
        // which is as close to a single request as can be assumed.
        int batchSize = Math.Min(metadata?.BatchSize ?? JustSayingConstants.MaximumSnsBatchSize, JustSayingConstants.MaximumSnsBatchSize);

        return
        [
            .. messages
                .Chunk(batchSize)
                .Select(chunk => new PreparedBatch(null, chunk.Length, token => publisher.PublishBatchAsync(chunk, metadata, token)))
        ];
    }

    /// <summary>
    /// Sends prepared requests: those to the same destination one after another, and those to different
    /// destinations (which a dynamic topic publication can have many of) concurrently.
    /// </summary>
    /// <param name="batches">The prepared requests.</param>
    /// <param name="send">A delegate that sends one of the requests.</param>
    public static async Task SendAllAsync(this IEnumerable<PreparedBatch> batches, Func<PreparedBatch, Task> send)
    {
        foreach (var destinations in batches.GroupBy(static batch => batch.Destination).Chunk(MaximumConcurrentDestinations))
        {
            await Task.WhenAll(destinations.Select(SendInOrderAsync)).ConfigureAwait(false);
        }

        async Task SendInOrderAsync(IEnumerable<PreparedBatch> destination)
        {
            foreach (var batch in destination)
            {
                await send(batch).ConfigureAwait(false);
            }
        }
    }
}
