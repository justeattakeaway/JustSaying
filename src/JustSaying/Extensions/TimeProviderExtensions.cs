namespace JustSaying.Extensions;

/// <summary>
/// Waits and timeouts driven by a <see cref="TimeProvider"/>, with one spelling for every target
/// framework. All clock-dependent code in JustSaying goes through a <see cref="TimeProvider"/> so
/// that tests can fake time (see <c>BannedSymbols.txt</c>).
/// </summary>
internal static class TimeProviderExtensions
{
    /// <summary>
    /// Creates a task that completes after <paramref name="delay"/> on <paramref name="timeProvider"/>'s clock.
    /// </summary>
    public static Task DelayAsync(this TimeProvider timeProvider, TimeSpan delay, CancellationToken cancellationToken = default)
    {
#if NET8_0_OR_GREATER
        return Task.Delay(delay, timeProvider, cancellationToken);
#else
        return TimeProviderTaskExtensions.Delay(timeProvider, delay, cancellationToken);
#endif
    }

    /// <summary>
    /// Creates a <see cref="CancellationTokenSource"/> that cancels after <paramref name="delay"/> on
    /// <paramref name="timeProvider"/>'s clock.
    /// </summary>
    public static CancellationTokenSource CreateTimeoutSource(this TimeProvider timeProvider, TimeSpan delay)
    {
#if NET8_0_OR_GREATER
        return new CancellationTokenSource(delay, timeProvider);
#else
        return TimeProviderTaskExtensions.CreateCancellationTokenSource(timeProvider, delay);
#endif
    }
}
