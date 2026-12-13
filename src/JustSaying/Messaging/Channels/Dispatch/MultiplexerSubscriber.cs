using JustSaying.AwsTools.MessageHandling.Dispatch;
using JustSaying.Messaging.Channels.Context;
using Microsoft.Extensions.Logging;

namespace JustSaying.Messaging.Channels.Dispatch;

internal class MultiplexerSubscriber(
    IMessageDispatcher dispatcher,
    string subscriberId,
    ILogger<MultiplexerSubscriber> logger,
    IRateLimiter rateLimiter = null) : IMultiplexerSubscriber
{
    private IAsyncEnumerable<IQueueMessageContext> _messageSource;

    public void Subscribe(IAsyncEnumerable<IQueueMessageContext> messageSource)
    {
        _messageSource = messageSource;
    }

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();

        logger.LogTrace("Starting up {StartupType} with Id {SubscriberId}",
            nameof(MultiplexerSubscriber),
            subscriberId);

        await foreach (IQueueMessageContext messageContext in _messageSource.WithCancellation(
                           stoppingToken))
        {
            stoppingToken.ThrowIfCancellationRequested();

            if (rateLimiter != null)
            {
                await rateLimiter.WaitAsync(stoppingToken).ConfigureAwait(false);
            }

            try
            {
                await dispatcher.DispatchMessageAsync(messageContext, stoppingToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // An exception escaping the middleware chain (for example a transient failure to delete
                // the message from SQS) must not stop this subscriber, otherwise it never dispatches
                // another message. The message was not deleted, so it will become visible again.
                logger.LogError(
                    ex,
                    "Subscriber {SubscriberId} failed to dispatch message with Id '{MessageId}' from queue '{QueueName}'.",
                    subscriberId,
                    messageContext.Message?.MessageId,
                    messageContext.QueueName);
            }
        }
    }
}
