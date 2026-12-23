using JustSaying.Extensions;
using JustSaying.Messaging.Monitoring;

// ReSharper disable once CheckNamespace
namespace JustSaying.Messaging.Middleware;

/// <summary>
/// This middleware measures the handler's execution duration and reports the results to an <see cref="IMessageMonitor"/>.
/// </summary>
/// <remarks>
/// Creates an instance of a <see cref="StopwatchMiddleware"/> that will report results to an
/// <see cref="IMessageMonitor"/>.
/// </remarks>
/// <param name="monitor">An <see cref="IMessageMonitor"/> to report results to.</param>
/// <param name="handlerType">The type of the handler that results should be reported against.</param>
public sealed class StopwatchMiddleware(IMessageMonitor monitor, Type handlerType) : MiddlewareBase<HandleMessageContext, bool>
{
    /// <summary>
    /// Gets or sets the clock used to time the handler. A subscription's pipeline sets this to the
    /// bus's clock when it is built.
    /// </summary>
    internal TimeProvider TimeProvider { get; set; } = TimeProvider.System;

    protected override async Task<bool> RunInnerAsync(HandleMessageContext context, Func<CancellationToken, Task<bool>> func, CancellationToken stoppingToken)
    {
        var timeProvider = TimeProvider;
        long started = timeProvider.GetTimestamp();

        try
        {
            using (monitor.MeasureDispatch(timeProvider))
            {
                return await func(stoppingToken).ConfigureAwait(false);
            }
        }
        finally
        {
            TimeSpan elapsed = timeProvider.GetElapsedTime(started);
            monitor.HandlerExecutionTime(handlerType, context.MessageType, elapsed);
            Monitoring.JustSayingDiagnostics.ProcessDuration.Record(
                elapsed.TotalSeconds,
                new KeyValuePair<string, object>("messaging.destination.name", context.QueueName),
                new KeyValuePair<string, object>("messaging.message.type", context.MessageType.ToReadableFullName()));
        }
    }
}
