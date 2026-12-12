using JustSaying.AwsTools.MessageHandling;

namespace JustSaying.AwsTools.QueueCreation;

/// <summary>
/// Subscribes an already-created queue to a topic, so a queue subscribed to several topics is created
/// (and its attributes and tags converged) once rather than once per topic. Implemented by
/// <see cref="AmazonQueueCreator"/>; a custom <see cref="IVerifyAmazonQueues"/> that doesn't implement
/// it is asked to ensure the queue and subscribe it to each topic in turn, as before.
/// </summary>
internal interface ISubscribeQueuesToTopics
{
    /// <summary>
    /// Returns a startup task that subscribes <paramref name="queue"/> to the topic
    /// <paramref name="queueConfig"/> names (creating a topic in this account if needed), with its filter
    /// policy and raw delivery setting. The queue must have been created by the time the task runs.
    /// </summary>
    Func<CancellationToken, Task> SubscribeQueueToTopic(string region, SqsReadConfiguration queueConfig, ISqsQueue queue);
}
