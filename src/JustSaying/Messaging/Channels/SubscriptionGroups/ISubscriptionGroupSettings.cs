namespace JustSaying.Messaging.Channels.SubscriptionGroups;

/// <summary>
/// A common interface for default and override subscription group settings.
/// </summary>
public interface ISubscriptionGroupSettings
{
    /// <summary>
    /// Gets the maximum number of messages that may be processed at once.
    /// </summary>
    public int ConcurrencyLimit { get; }

    /// <summary>
    /// Gets the size of the in memory buffer for each queue.
    /// </summary>
    public int BufferSize { get; }

    /// <summary>
    /// Gets the maximum amount of time to wait for messages to be available on each SQS queue in the
    /// created <see cref="ISubscriptionGroup"/> before resetting the connection.
    /// </summary>
    public TimeSpan ReceiveBufferReadTimeout { get; }

    /// <summary>
    /// Gets the duration SQS will wait for a message before returning if there are no messages.
    /// </summary>
    public TimeSpan ReceiveMessagesWaitTime { get; }

    /// <summary>
    /// Gets the size of the shared buffer for all queues in the created <see cref="ISubscriptionGroup"/>.
    /// </summary>
    public int MultiplexerCapacity { get; }

    /// <summary>
    /// Gets the maxiumum number of messages to fetch from SQS in each request.
    /// </summary>
    public int Prefetch { get; }

    /// <summary>
    /// Gets the type of concurrency limiting applied to message processing.
    /// </summary>
    public ConcurrencyLimitType ConcurrencyLimitType { get; }

    /// <summary>
    /// Gets whether the subscription group keeps extending the visibility timeout of the messages it
    /// has received until they are handled, so SQS doesn't deliver them again in the meantime.
    /// </summary>
    public bool VisibilityRenewal { get; }

    /// <summary>
    /// Gets the longest a subscription group will keep a message hidden from other consumers by
    /// renewing its visibility timeout, measured from when it was received.
    /// </summary>
    public TimeSpan MaxVisibilityRenewal { get; }
}
