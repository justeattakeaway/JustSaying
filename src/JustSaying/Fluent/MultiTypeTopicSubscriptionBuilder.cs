namespace JustSaying.Fluent;

/// <summary>
/// Configures how a multi-type queue is subscribed to one SNS topic, from
/// <see cref="MultiTypeQueueSubscriptionBuilder.SubscribeToTopic(TopicDestination, Action{MultiTypeTopicSubscriptionBuilder})"/>
/// or <see cref="MultiTypeQueueSubscriptionBuilder.SubscribeToTopic{TMessage}(Action{MultiTypeTopicSubscriptionBuilder})"/>.
/// This class cannot be inherited.
/// </summary>
public sealed class MultiTypeTopicSubscriptionBuilder
{
    internal MultiTypeTopicSubscriptionBuilder()
    {
    }

    internal string FilterPolicy { get; private set; }

    internal string TopicSourceAccount { get; private set; }

    /// <summary>
    /// Configures an SNS subscription filter policy, so only matching messages are delivered to the queue.
    /// </summary>
    /// <param name="filterPolicy">The SNS subscription filter policy, as JSON.</param>
    /// <returns>The current <see cref="MultiTypeTopicSubscriptionBuilder"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="filterPolicy"/> is <see langword="null"/> or whitespace.</exception>
    public MultiTypeTopicSubscriptionBuilder WithFilterPolicy(string filterPolicy)
    {
        if (string.IsNullOrWhiteSpace(filterPolicy)) throw new ArgumentException("Parameter cannot be null or whitespace.", nameof(filterPolicy));

        FilterPolicy = filterPolicy;
        return this;
    }

    /// <summary>
    /// Configures the AWS account that owns the topic, for a cross-account subscription, as
    /// <see cref="TopicSubscriptionBuilder{T}.WithTopicSourceAccount(string)"/> does for a single-type
    /// subscription. A topic in another account is not created: the queue is subscribed to the existing
    /// topic of that name in that account (in the bus region), whose owner must allow the subscription.
    /// </summary>
    /// <param name="accountId">The AWS account id that owns the topic.</param>
    /// <returns>The current <see cref="MultiTypeTopicSubscriptionBuilder"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="accountId"/> is <see langword="null"/> or whitespace.</exception>
    public MultiTypeTopicSubscriptionBuilder WithTopicSourceAccount(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId)) throw new ArgumentException("Parameter cannot be null or whitespace.", nameof(accountId));

        TopicSourceAccount = accountId;
        return this;
    }
}
