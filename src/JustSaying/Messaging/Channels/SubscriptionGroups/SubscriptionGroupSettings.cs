using JustSaying.AwsTools.MessageHandling;

namespace JustSaying.Messaging.Channels.SubscriptionGroups;

/// <summary>
/// The settings used by <see cref="SubscriptionGroupFactory"/> to create
/// a <see cref="ISubscriptionGroup"/>.
/// </summary>
public sealed class SubscriptionGroupSettings : ISubscriptionGroupSettings
{
    internal SubscriptionGroupSettings(
        string name,
        int concurrencyLimit,
        ConcurrencyLimitType concurrencyLimitType,
        int bufferSize,
        TimeSpan receiveBufferReadTimeout,
        TimeSpan receiveMessagesWaitTime,
        int multiplexerCapacity,
        int prefetch,
        bool visibilityRenewal,
        TimeSpan maxVisibilityRenewal,
        IReadOnlyCollection<SqsSource> queueSources)
    {
        VisibilityRenewal = visibilityRenewal;
        MaxVisibilityRenewal = maxVisibilityRenewal;
        ConcurrencyLimit = concurrencyLimit;
        ConcurrencyLimitType = concurrencyLimitType;
        BufferSize = bufferSize;
        ReceiveBufferReadTimeout = receiveBufferReadTimeout;
        ReceiveMessagesWaitTime = receiveMessagesWaitTime;
        MultiplexerCapacity = multiplexerCapacity;
        Prefetch = prefetch;
        QueueSources = queueSources;
        Name = name;
    }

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
    /// Gets the maximum number of messages to fetch from SQS in each request.
    /// </summary>
    public int Prefetch { get; }

    /// <summary>
    /// Gets the type of concurrency limiting applied to message processing.
    /// </summary>
    public ConcurrencyLimitType ConcurrencyLimitType { get; }

    /// <summary>
    /// The name of the created <see cref="ISubscriptionGroup"/>.
    /// </summary>
    public string Name { get; }

    /// <inheritdoc />
    public bool VisibilityRenewal { get; }

    /// <inheritdoc />
    public TimeSpan MaxVisibilityRenewal { get; }

    /// <summary>
    /// A collection of <see cref="SqsSource"/> to read messages from.
    /// </summary>
    public IReadOnlyCollection<SqsSource> QueueSources { get; }
}
