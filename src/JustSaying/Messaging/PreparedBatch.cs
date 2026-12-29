namespace JustSaying.Messaging;

/// <summary>
/// A single request to publish a batch of messages, which has been prepared but not yet sent.
/// </summary>
/// <param name="destination">The topic or queue the request publishes to, if known.</param>
/// <param name="messageCount">The number of messages the request publishes.</param>
/// <param name="send">A delegate that sends the request. It may be called more than once.</param>
internal sealed class PreparedBatch(string destination, int messageCount, Func<CancellationToken, Task> send)
{
    /// <summary>
    /// Gets the topic or queue the request publishes to, or <see langword="null"/> if it isn't known.
    /// </summary>
    public string Destination { get; } = destination;

    /// <summary>
    /// Gets the number of messages the request publishes.
    /// </summary>
    public int MessageCount { get; } = messageCount;

    /// <summary>
    /// Sends the request.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token to use.</param>
    public Task SendAsync(CancellationToken cancellationToken) => send(cancellationToken);
}
