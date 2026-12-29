using System.Collections.Concurrent;
using JustSaying.Extensions;
using JustSaying.Messaging;
using JustSaying.Messaging.Interrogation;
using Microsoft.Extensions.Logging;

namespace JustSaying.Fluent;

internal sealed class DynamicAddressMessagePublisher(
    string topicArnTemplate,
    Func<string, object, string> topicAddressCustomizer,
    Func<string, StaticAddressPublicationConfiguration> staticConfigBuilder,
    ILoggerFactory loggerFactory) : IMessagePublisher, IMessageBatchPublisher, IPreparedBatchPublisher
{
    private readonly string _topicArnTemplate = topicArnTemplate;
    private readonly ConcurrentDictionary<string, Lazy<Task<StaticAddressPublicationConfiguration>>> _publisherConfigurationCache = new();
    private readonly ILogger<DynamicMessagePublisher> _logger = loggerFactory.CreateLogger<DynamicMessagePublisher>();
    private readonly Func<string, object, string> _topicAddressCustomizer = topicAddressCustomizer;
    private readonly Func<string, StaticAddressPublicationConfiguration> _staticConfigBuilder = staticConfigBuilder;

    /// <inheritdoc/>
    public InterrogationResult Interrogate()
    {
        var publishers = _publisherConfigurationCache
            .Where(x => x.Value.Value.Status == TaskStatus.RanToCompletion)
            .OrderBy(x => x.Key)
            .ToDictionary(x => x.Key, x => x.Value.Value.Result.Publisher.Interrogate());

        return new InterrogationResult(new
        {
            Publishers = publishers,
        });
    }

    /// <inheritdoc/>
    public Task StartAsync(CancellationToken stoppingToken) => Task.CompletedTask;

    /// <inheritdoc/>
    public async Task PublishAsync<TMessage>(TMessage message, PublishMetadata metadata, CancellationToken cancellationToken) where TMessage : class
    {
        string topicArn = _topicAddressCustomizer(_topicArnTemplate, message);
        var publisherConfig = await GetPublisherConfigAsync(topicArn, cancellationToken).ConfigureAwait(false);
        await publisherConfig.Publisher.PublishAsync(message, metadata, cancellationToken);
    }

    /// <inheritdoc/>
    public Task PublishAsync<TMessage>(TMessage message, CancellationToken cancellationToken) where TMessage : class
        => PublishAsync(message, null, cancellationToken);

    /// <inheritdoc/>
    public async Task PublishBatchAsync<TMessage>(IEnumerable<TMessage> messages, PublishBatchMetadata metadata, CancellationToken cancellationToken) where TMessage : class
    {
        var batches = await PrepareBatchAsync(messages.ToList(), metadata, cancellationToken).ConfigureAwait(false);
        await batches.SendAllAsync(batch => batch.SendAsync(cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<PreparedBatch>> PrepareBatchAsync<TMessage>(IReadOnlyCollection<TMessage> messages, PublishBatchMetadata metadata, CancellationToken cancellationToken) where TMessage : class
    {
        var batches = new List<PreparedBatch>();
        foreach (var groupByTopic in messages.GroupBy(x => _topicAddressCustomizer(_topicArnTemplate, x)))
        {
            string topicArn = groupByTopic.Key;
            var batch = groupByTopic.ToList();

            var publisherConfig = await GetPublisherConfigAsync(topicArn, cancellationToken).ConfigureAwait(false);
            batches.AddRange(await publisherConfig.BatchPublisher.PrepareAsync(batch, metadata, cancellationToken).ConfigureAwait(false));
        }

        return batches;
    }

    private async Task<StaticAddressPublicationConfiguration> GetPublisherConfigAsync(string topicArn, CancellationToken cancellationToken)
    {
        var lazyConfig = _publisherConfigurationCache.GetOrAdd(topicArn, CreateLazyPublisherConfig);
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
            ((ICollection<KeyValuePair<string, Lazy<Task<StaticAddressPublicationConfiguration>>>>)_publisherConfigurationCache)
                .Remove(new KeyValuePair<string, Lazy<Task<StaticAddressPublicationConfiguration>>>(topicArn, lazyConfig));
            throw;
        }
    }

    private Lazy<Task<StaticAddressPublicationConfiguration>> CreateLazyPublisherConfig(string topicArn)
        => new(async () =>
        {
            _logger.LogDebug("Publisher configuration for topic {TopicArn} not found. Creating new configuration", topicArn);
            var config = _staticConfigBuilder(topicArn);

            if (config.StartupTask is { } startupTask)
            {
                await startupTask(CancellationToken.None).ConfigureAwait(false);
            }

            return config;
        });
}
