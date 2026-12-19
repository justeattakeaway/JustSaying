namespace JustSaying.Messaging.Monitoring;

internal sealed class Operation : IDisposable
{
    private readonly IMessageMonitor _messageMonitor;
    private readonly Action<TimeSpan, IMessageMonitor> _onComplete;
    private readonly TimeProvider _timeProvider;
    private readonly long _started;

    internal Operation(IMessageMonitor messageMonitor, TimeProvider timeProvider, Action<TimeSpan, IMessageMonitor> onComplete)
    {
        _messageMonitor = messageMonitor ?? throw new ArgumentNullException(nameof(messageMonitor));
        _onComplete = onComplete ?? throw new ArgumentNullException(nameof(onComplete));

        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _started = _timeProvider.GetTimestamp();
    }

    public void Dispose()
    {
        _onComplete(_timeProvider.GetElapsedTime(_started), _messageMonitor);
    }
}