namespace JustSaying.Messaging.Channels.Dispatch;

/// <summary>
/// A simple token bucket rate limiter that allows a maximum number of operations per second.
/// Tokens are replenished every second back to the maximum.
/// </summary>
internal sealed class TokenBucketRateLimiter : IRateLimiter
{
    private readonly SemaphoreSlim _semaphore;
    private readonly ITimer _replenishTimer;
    private readonly int _maxTokens;
    private int _disposed;
    private int _replenishing;

    /// <summary>
    /// Creates a new <see cref="TokenBucketRateLimiter"/>.
    /// </summary>
    /// <param name="maxPerSecond">The maximum number of tokens available per second. Must be greater than zero.</param>
    public TokenBucketRateLimiter(int maxPerSecond)
        : this(maxPerSecond, TimeSpan.FromSeconds(1), TimeProvider.System)
    {
    }

    /// <summary>
    /// Creates a new <see cref="TokenBucketRateLimiter"/> that replenishes on the given period.
    /// Pass <see cref="Timeout.InfiniteTimeSpan"/> to disable automatic replenishment so that
    /// tests can drive <see cref="Replenish"/> deterministically.
    /// </summary>
    internal TokenBucketRateLimiter(int maxPerSecond, TimeSpan replenishPeriod)
        : this(maxPerSecond, replenishPeriod, TimeProvider.System)
    {
    }

    /// <summary>
    /// Creates a new <see cref="TokenBucketRateLimiter"/> that replenishes on the given period of
    /// <paramref name="timeProvider"/>'s clock.
    /// </summary>
    internal TokenBucketRateLimiter(int maxPerSecond, TimeSpan replenishPeriod, TimeProvider timeProvider)
    {
        if (maxPerSecond <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxPerSecond), maxPerSecond, "Value must be greater than zero.");
        }

        if (timeProvider == null) throw new ArgumentNullException(nameof(timeProvider));

        _maxTokens = maxPerSecond;
        _semaphore = new SemaphoreSlim(maxPerSecond, maxPerSecond);
        _replenishTimer = timeProvider.CreateTimer(_ => Replenish(), null, replenishPeriod, replenishPeriod);
    }

    /// <summary>
    /// Asynchronously waits to acquire a token. Blocks if no tokens are available until
    /// a token is replenished or the cancellation token is triggered.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the wait.</param>
    /// <returns>A task that completes when a token has been acquired.</returns>
    public Task WaitAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(TokenBucketRateLimiter));
        }

        return _semaphore.WaitAsync(cancellationToken);
    }

    internal void Replenish()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        // Prevent overlapping timer callbacks from double-releasing tokens.
        if (Interlocked.CompareExchange(ref _replenishing, 1, 0) != 0)
        {
            return;
        }

        try
        {
            int tokensToRelease = _maxTokens - _semaphore.CurrentCount;

            if (tokensToRelease > 0)
            {
                _semaphore.Release(tokensToRelease);
            }
        }
        catch (ObjectDisposedException)
        {
            // Dispose() was called concurrently — safe to ignore.
        }
        finally
        {
            Volatile.Write(ref _replenishing, 0);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _replenishTimer.Dispose();
        _semaphore.Dispose();
    }
}
