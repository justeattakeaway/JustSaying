using Amazon.SQS.Model;
using JustSaying.AwsTools.MessageHandling;
using JustSaying.Messaging.Channels.Flow;
using JustSaying.Messaging.MessageSerialization;

namespace JustSaying.Messaging.Channels.Context;

/// <inheritdoc />
public sealed class QueueMessageContext : IQueueMessageContext
{
    private readonly SqsQueueReader _queueReader;

    /// <summary>
    /// A handle for a given message to be deleted from the queue it was read from.
    /// </summary>
    /// <param name="message">The <see cref="Amazon.SQS.Model.Message"/> to be handled.</param>
    /// <param name="queueReader">The <see cref="SqsQueueReader"/> the message was read from.</param>
    /// <param name="messageConverter"></param>
    internal QueueMessageContext(Message message, SqsQueueReader queueReader, IInboundMessageConverter messageConverter)
    {
        Message = message ?? throw new ArgumentNullException(nameof(message));
        _queueReader = queueReader ?? throw new ArgumentNullException(nameof(queueReader));
        MessageConverter = messageConverter;
    }

    /// <inheritdoc />
    public Message Message { get; }

    /// <inheritdoc />
    public Uri QueueUri => _queueReader.Uri;

    /// <inheritdoc />
    public string QueueName => _queueReader.QueueName;

    public IInboundMessageConverter MessageConverter { get; }

    /// <summary>
    /// Gets or sets the lease the subscription group tracks this message with, if any.
    /// </summary>
    internal MessageLease Lease { get; set; }

    /// <inheritdoc />
    public async Task UpdateMessageVisibilityTimeout(TimeSpan visibilityTimeout, CancellationToken cancellationToken)
    {
        if (Lease is { } lease)
        {
            await lease.ReleaseVisibilityAsync().ConfigureAwait(false);
        }

        await _queueReader.ChangeMessageVisibilityAsync(Message.ReceiptHandle, visibilityTimeout, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DeleteMessage(CancellationToken cancellationToken)
    {
        if (Lease is { } lease)
        {
            await lease.ReleaseVisibilityAsync().ConfigureAwait(false);
        }

        await _queueReader.DeleteMessageAsync(Message.ReceiptHandle, cancellationToken).ConfigureAwait(false);
    }
}
