using System.Collections.Concurrent;
using JustSaying.Extensions;
using JustSaying.Messaging;
using JustSaying.Messaging.Interrogation;
using JustSaying.Models;
using Microsoft.Extensions.Logging;

namespace JustSaying.Fluent;

internal sealed class DynamicMessagePublisher(
    Func<Message, string> topicNameCustomizer,
    Func<string, StaticPublicationConfiguration> staticConfigBuilder,
    ILoggerFactory loggerFactory) : IMessagePublisher, IMessageBatchPublisher
{
    private readonly ConcurrentDictionary<string, Lazy<Task<StaticPublicationConfiguration>>> _publisherConfigurationCache = new();
    private readonly ILogger<DynamicMessagePublisher> _logger = loggerFactory.CreateLogger<DynamicMessagePublisher>();
    private readonly Func<Message, string> _topicNameCustomizer = topicNameCustomizer;
    private readonly Func<string, StaticPublicationConfiguration> _staticConfigBuilder = staticConfigBuilder;

    /// <inheritdoc/>
    public InterrogationResult Interrogate()
    {
        var publishers = GetInterrogationResultForTasks(static config => config.Publisher.Interrogate());

        return new InterrogationResult(new
        {
            Publishers = publishers,
        });
    }

    /// <inheritdoc/>
    public Task StartAsync(CancellationToken stoppingToken) => Task.CompletedTask;

    /// <inheritdoc/>
    public async Task PublishAsync(Message message, PublishMetadata metadata, CancellationToken cancellationToken)
    {
        string topicName = _topicNameCustomizer(message);
        var publisherConfig = await GetPublisherConfigAsync(topicName, cancellationToken).ConfigureAwait(false);
        await publisherConfig.Publisher.PublishAsync(message, metadata, cancellationToken);
    }

    /// <inheritdoc/>
    public Task PublishAsync(Message message, CancellationToken cancellationToken)
        => PublishAsync(message, null, cancellationToken);

    /// <inheritdoc/>
    public async Task PublishAsync(IEnumerable<Message> messages, PublishBatchMetadata metadata, CancellationToken cancellationToken)
    {
        var publisherTask = new List<Task>();
        foreach (var groupByType in messages.GroupBy(x => x.GetType()))
        {
            foreach (var groupByTopic in groupByType.GroupBy(x => _topicNameCustomizer(x)))
            {
                string topicName = groupByTopic.Key;
                var batch = groupByTopic.ToList();
                var publisherConfig = await GetPublisherConfigAsync(topicName, cancellationToken).ConfigureAwait(false);
                publisherTask.Add(publisherConfig.BatchPublisher.PublishAsync(batch, metadata, cancellationToken));
            }
        }

        await Task.WhenAll(publisherTask).ConfigureAwait(false);
    }

    private Dictionary<string, InterrogationResult> GetInterrogationResultForTasks(Func<StaticPublicationConfiguration, InterrogationResult> interrogate) =>
        _publisherConfigurationCache
            .Where(w => w.Value.Value.Status == TaskStatus.RanToCompletion)
            .OrderBy(o => o.Key)
            .ToDictionary(x => x.Key, x => interrogate(x.Value.Value.Result));

    private async Task<StaticPublicationConfiguration> GetPublisherConfigAsync(string topicName, CancellationToken cancellationToken)
    {
        var lazyConfig = _publisherConfigurationCache.GetOrAdd(topicName, CreateLazyPublisherConfig);
        var configTask = lazyConfig.Value;

        try
        {
            // The initialization is shared by every publish to this topic, so it is not tied to
            // this caller's token; the caller can still stop waiting for it.
            return await configTask.WithCancellation(cancellationToken).ConfigureAwait(false);
        }
        catch when (configTask.IsFaulted || configTask.IsCanceled)
        {
            // Don't cache a failed initialization, so that the next publish tries again.
            ((ICollection<KeyValuePair<string, Lazy<Task<StaticPublicationConfiguration>>>>)_publisherConfigurationCache)
                .Remove(new KeyValuePair<string, Lazy<Task<StaticPublicationConfiguration>>>(topicName, lazyConfig));
            throw;
        }
    }

    private Lazy<Task<StaticPublicationConfiguration>> CreateLazyPublisherConfig(string topicName)
        => new(async () =>
        {
            _logger.LogDebug("Publisher configuration for topic {TopicName} not found. Initializing Topic.", topicName);
            var config = _staticConfigBuilder(topicName);
            await config.StartupTask(CancellationToken.None).ConfigureAwait(false);
            return config;
        });
}
