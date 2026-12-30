using JustSaying.AwsTools.QueueCreation;

namespace JustSaying.Fluent;

/// <summary>
/// Configures the SNS topic JustSaying creates for a publication registered against a
/// <see cref="TopicDestination"/> that JustSaying owns (<see cref="TopicDestination.Named(string, Action{TopicInfrastructure})"/>
/// or <see cref="TopicDestination.ByConvention(Action{TopicInfrastructure})"/>). A pre-existing topic
/// (<see cref="TopicDestination.FromArn(string)"/>) is never created, so it offers no such configuration.
/// This class cannot be inherited.
/// </summary>
public sealed class TopicInfrastructure
{
    internal TopicInfrastructure()
    { }

    internal Dictionary<string, string> Tags { get; } = new(StringComparer.Ordinal);

    internal ServerSideEncryption Encryption { get; private set; }

    internal int? MaximumMessageSize { get; private set; }

    /// <summary>
    /// Creates a tag with no value that will be assigned to the SNS topic.
    /// </summary>
    /// <param name="key">The key for the tag.</param>
    /// <returns>The current <see cref="TopicInfrastructure"/>.</returns>
    /// <remarks>Tag keys are case-sensitive. A new tag with a key identical to that of an existing one will overwrite it.</remarks>
    /// <exception cref="ArgumentException"><paramref name="key"/> is <see langword="null"/> or whitespace.</exception>
    public TopicInfrastructure WithTag(string key) => WithTag(key, null);

    /// <summary>
    /// Creates a tag with a value that will be assigned to the SNS topic.
    /// </summary>
    /// <param name="key">The key for the tag.</param>
    /// <param name="value">The value associated with this tag.</param>
    /// <returns>The current <see cref="TopicInfrastructure"/>.</returns>
    /// <remarks>Tag keys are case-sensitive. A new tag with a key identical to that of an existing one will overwrite it.</remarks>
    /// <exception cref="ArgumentException"><paramref name="key"/> is <see langword="null"/> or whitespace.</exception>
    public TopicInfrastructure WithTag(string key, string value)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("A topic tag key cannot be null or only whitespace", nameof(key));
        }

        Tags[key] = value ?? string.Empty;
        return this;
    }

    /// <summary>
    /// Configures the maximum size of a message the topic accepts, which SNS defaults to 256 KiB and allows to be
    /// raised to 1 MiB.
    /// </summary>
    /// <param name="maximumMessageSize">The maximum message size, in bytes.</param>
    /// <returns>The current <see cref="TopicInfrastructure"/>.</returns>
    /// <remarks>
    /// <para>
    /// This is applied to the topic as its <c>MaximumMessageSize</c> attribute, on creation and on later starts, and
    /// is the limit that messages are compressed and batched to fit. When it isn't configured the attribute is left
    /// alone, and the topic is assumed to have the SNS default.
    /// </para>
    /// <para>
    /// A topic with a limit above 256 KiB supports only Amazon SQS, Amazon Data Firehose and AWS Lambda
    /// subscriptions, and at most 100 subscriptions in total.
    /// See https://docs.aws.amazon.com/sns/latest/dg/large-message-payloads.html.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="maximumMessageSize"/> is outside the range SNS accepts, 1 KiB to 1 MiB.
    /// </exception>
    public TopicInfrastructure WithMaximumMessageSize(int maximumMessageSize)
    {
        MaximumMessageSize = MaximumMessageSizeValidator.ValidateForTopic(maximumMessageSize);
        return this;
    }

    /// <summary>
    /// Configures server-side encryption for the topic.
    /// </summary>
    /// <param name="encryption">The server-side encryption to apply when the topic is created.</param>
    /// <returns>The current <see cref="TopicInfrastructure"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="encryption"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The <see cref="ServerSideEncryption.KmsMasterKeyId"/> of <paramref name="encryption"/> is
    /// <see langword="null"/>, empty or whitespace.
    /// </exception>
    public TopicInfrastructure WithEncryption(ServerSideEncryption encryption)
    {
        if (encryption == null) throw new ArgumentNullException(nameof(encryption));
        if (string.IsNullOrWhiteSpace(encryption.KmsMasterKeyId))
        {
            throw new ArgumentException(
                $"The {nameof(ServerSideEncryption.KmsMasterKeyId)} of the encryption cannot be null, empty or only whitespace.",
                nameof(encryption));
        }

        Encryption = encryption;
        return this;
    }

    /// <summary>
    /// Configures server-side encryption for the topic with the specified KMS master key.
    /// </summary>
    /// <param name="kmsMasterKeyId">The id of the KMS master key to encrypt the topic with.</param>
    /// <returns>The current <see cref="TopicInfrastructure"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="kmsMasterKeyId"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="kmsMasterKeyId"/> is empty or whitespace.</exception>
    public TopicInfrastructure WithEncryption(string kmsMasterKeyId)
    {
        if (kmsMasterKeyId == null) throw new ArgumentNullException(nameof(kmsMasterKeyId));
        if (string.IsNullOrWhiteSpace(kmsMasterKeyId)) throw new ArgumentException("A KMS master key id cannot be empty or only whitespace.", nameof(kmsMasterKeyId));

        return WithEncryption(new ServerSideEncryption { KmsMasterKeyId = kmsMasterKeyId });
    }
}
