using Amazon;
using Amazon.SQS;
using Amazon.SQS.Model;
using JustSaying.AwsTools;
using JustSaying.AwsTools.MessageHandling;
using JustSaying.Extensions;
using JustSaying.Messaging.Interrogation;
using Microsoft.Extensions.Logging;

namespace JustSaying.Fluent;

/// <summary>
/// A queue that is constructed from a Queue URL, that has no behaviour.
/// </summary>
internal sealed class QueueAddressQueue : ISqsQueue
{
    private readonly IAmazonSQS _client;

    public QueueAddressQueue(QueueAddress queueAddress, IAmazonSQS sqsClient)
    {
        _client = sqsClient;

        Uri = queueAddress.QueueUrl;
        var pathSegments = queueAddress.QueueUrl.Segments.Select(x => x.Trim('/')).Where(x => !string.IsNullOrEmpty(x)).ToArray();
        if (pathSegments.Length != 2) throw new ArgumentException("Queue Url was not correctly formatted. Path should contain 2 segments.");

        var region = RegionEndpoint.GetBySystemName(queueAddress.RegionName);
        var accountId = pathSegments[0];
        var resource = pathSegments[1];
        RegionSystemName = region.SystemName;
        AccountId = accountId;
        QueueName = resource;
        Arn = new Arn { Partition = region.PartitionName, Service = "sqs", Region = region.SystemName, AccountId = accountId, Resource = resource }.ToString();
    }

    public InterrogationResult Interrogate()
    {
        return InterrogationResult.Empty;
    }

    public string QueueName { get; }
    public string RegionSystemName { get; }
    public string AccountId { get; }
    public Uri Uri { get; }
    public string Arn { get; }

    /// <summary>
    /// Gets the queue's visibility timeout: declared by the subscription, or read from the queue when the
    /// bus starts. <see langword="null"/> when neither gave a value, in which case the queue's messages
    /// don't have their visibility renewed.
    /// </summary>
    internal TimeSpan? VisibilityTimeout { get; private set; }

    internal static TimeSpan ValidateDeclaredVisibilityTimeout(TimeSpan visibilityTimeout)
    {
        if (visibilityTimeout < TimeSpan.FromSeconds(1) || visibilityTimeout > TimeSpan.FromHours(12))
        {
            throw new ArgumentOutOfRangeException(
                nameof(visibilityTimeout),
                visibilityTimeout,
                "The visibility timeout must be between one second and twelve hours.");
        }

        return visibilityTimeout;
    }

    internal async Task<bool> ExistsAsync(CancellationToken cancellationToken)
        => await GetAttributesAsync(cancellationToken).ConfigureAwait(false) is not null;

    /// <summary>
    /// Creates the startup task for a subscription to this queue, which learns the queue's visibility
    /// timeout so its messages can have their visibility renewed, and checks that the queue exists if asked.
    /// </summary>
    /// <param name="declaredVisibilityTimeout">The visibility timeout the subscription declared, if any. It is used as given, and saves reading the queue's.</param>
    /// <param name="checkExistence">Whether to fail startup if the queue doesn't exist.</param>
    /// <param name="logger">Where to warn when the visibility timeout can't be read, or differs from the declared one.</param>
    internal Func<CancellationToken, Task> CreateSubscriberStartupTask(TimeSpan? declaredVisibilityTimeout, bool checkExistence, ILogger logger)
    {
        VisibilityTimeout = declaredVisibilityTimeout;

        return async cancellationToken =>
        {
            if (declaredVisibilityTimeout is { } declared)
            {
                if (!checkExistence)
                {
                    return;
                }

                var read = await GetAttributesAsync(cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException($"SQS queue '{QueueName}' with URL '{Uri}' does not exist.");

                if (read > TimeSpan.Zero && read != declared)
                {
                    logger.LogWarning(
                        "The visibility timeout declared for queue '{QueueName}' ({DeclaredSeconds}s) differs from the queue's own ({ActualSeconds}s). " +
                        "JustSaying uses the declared one to decide when to renew visibility, so messages may be renewed too late (and handled twice) or more often than needed.",
                        QueueName,
                        declared.TotalSeconds,
                        read.TotalSeconds);
                }

                return;
            }

            TimeSpan? visibilityTimeout;
            try
            {
                visibilityTimeout = await GetAttributesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!checkExistence && ex is not OperationCanceledException)
            {
                logger.LogWarning(
                    ex,
                    "Could not read the visibility timeout of queue '{QueueName}', so its messages won't have their visibility renewed and receives will be sized for a {DefaultSeconds}s timeout. " +
                    "Grant sqs:GetQueueAttributes on the queue, or declare its visibility timeout on the subscription with WithVisibilityTimeout.",
                    QueueName,
                    JustSayingConstants.DefaultVisibilityTimeout.TotalSeconds);
                return;
            }

            if (visibilityTimeout is null)
            {
                if (checkExistence)
                {
                    throw new InvalidOperationException($"SQS queue '{QueueName}' with URL '{Uri}' does not exist.");
                }

                logger.LogWarning(
                    "Could not read the visibility timeout of queue '{QueueName}' with URL '{QueueUrl}', as it does not exist.",
                    QueueName,
                    Uri);
                return;
            }

            VisibilityTimeout = visibilityTimeout;
        };
    }

    /// <summary>
    /// Reads the queue's visibility timeout, or returns <see langword="null"/> if the queue doesn't exist.
    /// </summary>
    private async Task<TimeSpan?> GetAttributesAsync(CancellationToken cancellationToken)
    {
        var request = new GetQueueAttributesRequest
        {
            QueueUrl = Uri.AbsoluteUri,
            AttributeNames = [JustSayingConstants.AttributeArn, JustSayingConstants.AttributeVisibilityTimeout]
        };

        GetQueueAttributesResponse response;
        try
        {
            response = await _client.GetQueueAttributesAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (QueueDoesNotExistException)
        {
            return null;
        }

        return response?.Attributes is { } attributes
               && attributes.TryGetValue(JustSayingConstants.AttributeVisibilityTimeout, out var value)
               && int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
            ? TimeSpan.FromSeconds(seconds)
            : TimeSpan.Zero;
    }

    public Task DeleteMessageAsync(string queueUrl, string receiptHandle, CancellationToken cancellationToken)
        => _client.DeleteMessageAsync(queueUrl, receiptHandle, cancellationToken);

    public Task TagQueueAsync(string queueUrl, Dictionary<string, string> tags, CancellationToken cancellationToken)
        => _client.TagQueueAsync(queueUrl, tags, cancellationToken);

    public Task<IList<Message>> ReceiveMessagesAsync(string queueUrl, int maxNumOfMessages, int secondsWaitTime, IList<string> attributesToLoad, CancellationToken cancellationToken)
        => _client.ReceiveMessagesAsync(queueUrl, maxNumOfMessages, secondsWaitTime, attributesToLoad, cancellationToken);

    public Task ChangeMessageVisibilityAsync(string queueUrl, string receiptHandle, int visibilityTimeoutInSeconds, CancellationToken cancellationToken)
        => _client.ChangeMessageVisibilityAsync(queueUrl, receiptHandle, visibilityTimeoutInSeconds, cancellationToken);

    public Task<ChangeMessageVisibilityBatchResponse> ChangeMessageVisibilityBatchAsync(string queueUrl, List<ChangeMessageVisibilityBatchRequestEntry> entries, CancellationToken cancellationToken)
        => _client.ChangeMessageVisibilityBatchAsync(queueUrl, entries, cancellationToken);

}
