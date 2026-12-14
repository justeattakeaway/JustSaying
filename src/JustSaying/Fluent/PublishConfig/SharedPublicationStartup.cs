namespace JustSaying.Fluent;

/// <summary>
/// Lets publications that target the same topic or queue (such as the <c>T</c> and
/// <c>CloudEvent&lt;T&gt;</c> publications a CloudEvents registration adds) create it, and converge its
/// attributes, policy and tags, once between them rather than once each. The first publication to
/// register a resource under a key owns it; later ones reuse its instance and its startup, which runs at
/// most once however many publications await it (unless it fails, when the next attempt runs it again).
/// </summary>
internal sealed class SharedPublicationStartup
{
    private readonly object _lock = new();
    private readonly Dictionary<string, object> _entries = new(StringComparer.Ordinal);

    /// <summary>
    /// Returns the resource and startup registered under <paramref name="key"/>, registering
    /// <paramref name="resource"/> and <paramref name="startup"/> if none is yet.
    /// </summary>
    /// <param name="key">Identifies the resource, for example <c>topic:orders</c>.</param>
    /// <param name="resource">This publication's instance of the resource.</param>
    /// <param name="startup">This publication's startup for the resource.</param>
    /// <returns>The shared resource, and a startup that runs the shared startup once.</returns>
    public (TResource Resource, Func<CancellationToken, Task> Startup) GetOrAdd<TResource>(
        string key,
        TResource resource,
        Func<CancellationToken, Task> startup)
        where TResource : class
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(key, out var existing))
            {
                existing = new Entry<TResource>(resource, startup);
                _entries.Add(key, existing);
            }

            var entry = (Entry<TResource>)existing;
            return (entry.Resource, entry.RunAsync);
        }
    }

    /// <summary>
    /// Gets the number of distinct resources registered, for tests.
    /// </summary>
    internal int Count
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    private sealed class Entry<TResource>(TResource resource, Func<CancellationToken, Task> startup)
    {
        private readonly object _lock = new();
        private Task _task;

        public TResource Resource { get; } = resource;

        public Task RunAsync(CancellationToken cancellationToken)
        {
            lock (_lock)
            {
                if (_task is null || _task.IsFaulted || _task.IsCanceled)
                {
                    _task = startup(cancellationToken);
                }

                return _task;
            }
        }
    }
}
