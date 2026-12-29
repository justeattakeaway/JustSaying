using System.Globalization;
using System.Runtime.CompilerServices;
using Amazon.Runtime;
using Amazon.SimpleNotificationService;
using Amazon.SQS;
using Amazon.SQS.Model;
using JustSaying.Fluent;
using JustSaying.Messaging;

namespace JustSaying.AwsTools.MessageHandling;

/// <summary>
/// Reads the <c>MaximumMessageSize</c> attribute of a topic or queue.
/// </summary>
internal static class DestinationMaximumMessageSize
{
    /// <summary>
    /// Gets the maximum message size from a topic's or queue's attributes.
    /// </summary>
    /// <remarks>
    /// SNS only returns the attribute when it has been explicitly set, so its absence means the default.
    /// </remarks>
    /// <param name="attributes">The attributes of the topic or queue.</param>
    /// <param name="defaultMaximumMessageSize">The maximum that applies when the attribute isn't set.</param>
    public static int FromAttributes(Dictionary<string, string> attributes, int defaultMaximumMessageSize)
        => attributes is not null &&
           attributes.TryGetValue(JustSayingConstants.AttributeMaximumMessageSize, out var value) &&
           int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : defaultMaximumMessageSize;

    public static async Task<int> ReadFromTopicAsync(
        IAmazonSimpleNotificationService client,
        string topicArn,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await client.GetTopicAttributesAsync(topicArn, cancellationToken).ConfigureAwait(false);
            return FromAttributes(response.Attributes, JustSayingConstants.DefaultSnsMaximumMessageSize);
        }
        catch (AmazonServiceException ex)
        {
            throw new InvalidOperationException(
                $"Failed to read the maximum message size of SNS topic '{topicArn}'. Check that the topic exists and that the 'sns:GetTopicAttributes' permission is granted, or configure the size using WithMaximumMessageSize instead of WithMaximumMessageSizeFromTopic.",
                ex);
        }
    }

    public static async Task<int> ReadFromQueueAsync(
        IAmazonSQS client,
        Uri queueUrl,
        CancellationToken cancellationToken)
    {
        var request = new GetQueueAttributesRequest
        {
            QueueUrl = queueUrl.AbsoluteUri,
            AttributeNames = [JustSayingConstants.AttributeMaximumMessageSize]
        };

        try
        {
            var response = await client.GetQueueAttributesAsync(request, cancellationToken).ConfigureAwait(false);
            return FromAttributes(response.Attributes, JustSayingConstants.DefaultSqsMaximumMessageSize);
        }
        catch (AmazonServiceException ex)
        {
            throw new InvalidOperationException(
                $"Failed to read the maximum message size of SQS queue '{queueUrl}'. Check that the queue exists and that the 'sqs:GetQueueAttributes' permission is granted, or configure the size using WithMaximumMessageSize instead of WithMaximumMessageSizeFromQueue.",
                ex);
        }
    }

    /// <summary>
    /// Creates a startup task that reads a destination's maximum message size and has a converter use it.
    /// </summary>
    /// <param name="converter">The converter to give the maximum message size to.</param>
    /// <param name="sharedStartup">
    /// The optional startup shared with other publications to the same destination, which then read it once between them.
    /// </param>
    /// <param name="destination">Identifies the destination, for example its ARN.</param>
    /// <param name="read">Reads the maximum message size.</param>
    public static Func<CancellationToken, Task> CreateStartupTask(
        OutboundMessageConverter converter,
        SharedPublicationStartup sharedStartup,
        string destination,
        Func<CancellationToken, Task<int>> read)
    {
        var ownResult = new StrongBox<int>();

        async Task ReadAsync(CancellationToken cancellationToken)
            => ownResult.Value = await read(cancellationToken).ConfigureAwait(false);

        var (result, startup) = sharedStartup is null
            ? (ownResult, ReadAsync)
            : sharedStartup.GetOrAdd($"maximum-message-size:{destination}", ownResult, ReadAsync);

        return async cancellationToken =>
        {
            await startup(cancellationToken).ConfigureAwait(false);
            converter.UseMaximumMessageSizeOfDestination(result.Value);
        };
    }
}
