namespace JustSaying.Messaging.Monitoring;

internal static class MonitorExtensions
{
    public static Operation MeasureThrottle(this IMessageMonitor messageMonitor, TimeProvider timeProvider)
        => new(messageMonitor, timeProvider, (duration, monitor) =>
        {
            if (duration.TotalMilliseconds < 1) return;
            monitor.IncrementThrottlingStatistic();
            monitor.HandleThrottlingTime(duration);
            JustSayingDiagnostics.MessagesThrottled.Add(1);
        });

    public static Operation MeasureDispatch(this IMessageMonitor messageMonitor, TimeProvider timeProvider)
        => new(messageMonitor, timeProvider, (duration, monitor) => monitor.HandleTime(duration));

    public static Operation MeasureReceive(this IMessageMonitor messageMonitor, TimeProvider timeProvider, string queueName, string region)
        => new(messageMonitor, timeProvider,
            (duration, monitor) => monitor.ReceiveMessageTime(duration, queueName, region));

    public static Operation MeasurePublish(this IMessageMonitor messageMonitor, TimeProvider timeProvider)
        => new(messageMonitor, timeProvider, (duration, monitor) => monitor.PublishMessageTime(duration));
}
