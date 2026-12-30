using JustSaying.AwsTools;

namespace JustSaying.Fluent;

/// <summary>
/// Checks that a maximum message size is one that a topic's or queue's <c>MaximumMessageSize</c> attribute can have.
/// </summary>
internal static class MaximumMessageSizeValidator
{
    public static int ValidateForTopic(int maximumMessageSize)
        => Validate(maximumMessageSize, JustSayingConstants.MinimumSnsMessageSize, JustSayingConstants.MaximumSnsMessageSize);

    public static int ValidateForQueue(int maximumMessageSize)
        => Validate(maximumMessageSize, JustSayingConstants.MinimumSqsMessageSize, JustSayingConstants.MaximumSqsMessageSize);

    private static int Validate(int maximumMessageSize, int minimum, int maximum)
    {
        if (maximumMessageSize < minimum || maximumMessageSize > maximum)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumMessageSize),
                maximumMessageSize,
                $"The maximum message size must be between {minimum} and {maximum} bytes.");
        }

        return maximumMessageSize;
    }
}
