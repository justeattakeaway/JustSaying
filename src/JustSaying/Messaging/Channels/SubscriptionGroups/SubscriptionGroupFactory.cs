using JustSaying.AwsTools.MessageHandling;
using JustSaying.AwsTools.MessageHandling.Dispatch;
using JustSaying.AwsTools;
using JustSaying.Messaging.Channels.Dispatch;
using JustSaying.Messaging.Channels.Flow;
using JustSaying.Messaging.Channels.Multiplexer;
using JustSaying.Messaging.Channels.Receive;
using JustSaying.Messaging.Middleware.Receive;
using JustSaying.Messaging.Monitoring;
using Microsoft.Extensions.Logging;
using ReceiveMiddleware =
    JustSaying.Messaging.Middleware.MiddlewareBase<JustSaying.Messaging.Middleware.Receive.ReceiveMessagesContext,
        System.Collections.Generic.IList<Amazon.SQS.Model.Message>>;

namespace JustSaying.Messaging.Channels.SubscriptionGroups;

/// <summary>
/// Builds <see cref="ISubscriptionGroup"/>'s from the various components required.
/// </summary>
internal sealed class SubscriptionGroupFactory : ISubscriptionGroupFactory
{
    private readonly IMessageDispatcher _messageDispatcher;
    private readonly IMessageReceivePauseSignal _messageReceivePauseSignal;
    private readonly IMessageMonitor _monitor;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ReceiveMiddleware _defaultSqsMiddleware;

    /// <summary>
    /// Gets or sets the clock for the receive buffers and rate limiters this factory creates.
    /// </summary>
    internal TimeProvider TimeProvider { get; set; } = TimeProvider.System;

    /// <summary>
    /// Creates an instance of <see cref="SubscriptionGroupFactory"/>.
    /// </summary>
    /// <param name="messageDispatcher">The <see cref="IMessageDispatcher"/> to use to dispatch messages.</param>
    /// <param name="monitor">The <see cref="IMessageMonitor"/> used by the <see cref="IMessageReceiveBuffer"/>.</param>
    /// <param name="loggerFactory">The <see cref="ILoggerFactory"/> to use.</param>
    private SubscriptionGroupFactory(
        IMessageDispatcher messageDispatcher,
        IMessageMonitor monitor,
        ILoggerFactory loggerFactory)
    {
        _messageDispatcher = messageDispatcher;
        _monitor = monitor;
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
        _defaultSqsMiddleware =
            new DefaultReceiveMessagesMiddleware(_loggerFactory.CreateLogger<DefaultReceiveMessagesMiddleware>());
    }

    /// <summary>
    /// Creates an instance of <see cref="SubscriptionGroupFactory"/>.
    /// </summary>
    /// <param name="messageDispatcher">The <see cref="IMessageDispatcher"/> to use to dispatch messages.</param>
    /// <param name="messageReceivePauseSignal">The <see cref="IMessageReceivePauseSignal"/> used by the <see cref="IMessageReceiveBuffer"/>.</param>
    /// <param name="monitor">The <see cref="IMessageMonitor"/> used by the <see cref="IMessageReceiveBuffer"/>.</param>
    /// <param name="loggerFactory">The <see cref="ILoggerFactory"/> to use.</param>
    public SubscriptionGroupFactory(
        IMessageDispatcher messageDispatcher,
        IMessageReceivePauseSignal messageReceivePauseSignal,
        IMessageMonitor monitor,
        ILoggerFactory loggerFactory) : this(messageDispatcher, monitor, loggerFactory)
    {
        _messageReceivePauseSignal = messageReceivePauseSignal;
    }

    /// <summary>
    /// Creates a <see cref="ISubscriptionGroup"/> for the given configuration.
    /// </summary>
    /// <param name="defaults">The default values to use while building each <see cref="SubscriptionGroup"/>.</param>
    /// <param name="subscriptionGroupSettings"></param>
    /// <returns>An <see cref="ISubscriptionGroup"/> to run.</returns>
    public ISubscriptionGroup Create(
        SubscriptionGroupSettingsBuilder defaults,
        IDictionary<string, SubscriptionGroupConfigBuilder> subscriptionGroupSettings)
    {
        ReceiveMiddleware receiveMiddleware = defaults.SqsMiddleware ?? _defaultSqsMiddleware;

        var groups = subscriptionGroupSettings
            .Values
            .Select(builder => Create(receiveMiddleware, builder.Build(defaults)))
            .ToList();

        return new SubscriptionGroupCollection(
            groups,
            _loggerFactory.CreateLogger<SubscriptionGroupCollection>());
    }

    private ISubscriptionGroup Create(ReceiveMiddleware receiveMiddleware, SubscriptionGroupSettings settings)
    {
        var (flow, queueFlows) = CreateFlow(settings);

        // How many messages the group holds is limited by its flow, so the channels between the
        // receive buffers, the multiplexer and the subscribers only need to be big enough not to stall.
        var multiplexer = CreateMultiplexer(Math.Max(1, settings.ConcurrencyLimit));
        ICollection<IMessageReceiveBuffer> receiveBuffers = CreateBuffers(receiveMiddleware, settings, queueFlows);

        IRateLimiter rateLimiter = settings.ConcurrencyLimitType == ConcurrencyLimitType.MessagesPerSecond
            ? new TokenBucketRateLimiter(settings.ConcurrencyLimit, TimeSpan.FromSeconds(1), TimeProvider)
            : null;

        ICollection<IMultiplexerSubscriber> subscribers = CreateSubscribers(settings, rateLimiter, flow);

        foreach (IMessageReceiveBuffer receiveBuffer in receiveBuffers)
        {
            multiplexer.ReadFrom(receiveBuffer.Reader);
        }

        foreach (IMultiplexerSubscriber subscriber in subscribers)
        {
            subscriber.Subscribe(multiplexer.GetMessagesAsync());
        }

        return new SubscriptionGroup(
            settings,
            receiveBuffers,
            multiplexer,
            subscribers,
            rateLimiter,
            _loggerFactory.CreateLogger<SubscriptionGroup>(),
            flow);
    }

    private (SubscriptionGroupFlow Flow, Dictionary<SqsSource, QueueFlow> Queues) CreateFlow(SubscriptionGroupSettings settings)
    {
        int prefetch = Math.Max(1, settings.Prefetch);
        int limit = Math.Max(1, settings.ConcurrencyLimit);

        var visibilityTimeouts = settings.QueueSources.ToDictionary(source => source, source => VisibilityTimeoutOf(source.SqsQueue));

        // Aim for messages to wait no more than a quarter of the shortest lease for a handler.
        var shortestLease = visibilityTimeouts.Values.Where(vt => vt is not null).Select(vt => vt.Value).DefaultIfEmpty(JustSayingConstants.DefaultVisibilityTimeout).Min();
        var targetWait = TimeSpan.FromTicks((long)(shortestLease.Ticks * ReceiveCreditController.TargetWaitFraction));

        var credits = settings.ConcurrencyLimitType == ConcurrencyLimitType.MessagesPerSecond
            ? ReceiveCreditController.ForRate(limit, prefetch, targetWait)
            : new ReceiveCreditController(limit, prefetch, targetWait);

        var flow = new SubscriptionGroupFlow(
            settings.Name,
            credits,
            new VisibilityRenewalOptions(settings.VisibilityRenewal, settings.MaxVisibilityRenewal),
            TimeProvider,
            _loggerFactory.CreateLogger<SubscriptionGroupFlow>());

        var queues = settings.QueueSources.ToDictionary(source => source, source => flow.AddQueue(source.SqsQueue, visibilityTimeouts[source]));
        return (flow, queues);
    }

#pragma warning disable CS0618 // The queue types are obsolete for general use, not for JustSaying itself
    private static TimeSpan? VisibilityTimeoutOf(ISqsQueue queue)
    {
        // A queue JustSaying owns knows its timeout once created; one addressed by URL or ARN, once
        // declared by its subscription or read from the queue on startup.
        TimeSpan? visibilityTimeout = queue switch
        {
            SqsQueueByNameBase owned => owned.VisibilityTimeout,
            Fluent.QueueAddressQueue addressed => addressed.VisibilityTimeout,
            _ => null,
        };

        return visibilityTimeout > TimeSpan.Zero ? visibilityTimeout : null;
    }
#pragma warning restore CS0618

    private List<IMessageReceiveBuffer> CreateBuffers(
        ReceiveMiddleware receiveMiddleware,
        SubscriptionGroupSettings subscriptionGroupSettings,
        Dictionary<SqsSource, QueueFlow> queueFlows)
    {
        List<IMessageReceiveBuffer> buffers = [];

        var logger = _loggerFactory.CreateLogger<MessageReceiveBuffer>();

        foreach (SqsSource queue in subscriptionGroupSettings.QueueSources)
        {
            int prefetch = Math.Max(1, subscriptionGroupSettings.Prefetch);
            var buffer = new MessageReceiveBuffer(
                prefetch,
                prefetch,
                subscriptionGroupSettings.ReceiveBufferReadTimeout,
                subscriptionGroupSettings.ReceiveMessagesWaitTime,
                queue,
                receiveMiddleware,
                _messageReceivePauseSignal,
                _monitor,
                logger,
                TimeProvider,
                queueFlows[queue]);

            buffers.Add(buffer);
        }

        return buffers;
    }

    private MergingMultiplexer CreateMultiplexer(int channelCapacity)
    {
        return new MergingMultiplexer(
            channelCapacity,
            _loggerFactory.CreateLogger<MergingMultiplexer>());
    }

    private List<IMultiplexerSubscriber> CreateSubscribers(SubscriptionGroupSettings settings, IRateLimiter rateLimiter, SubscriptionGroupFlow flow)
    {
        var logger = _loggerFactory.CreateLogger<MultiplexerSubscriber>();

        return Enumerable.Range(0, settings.ConcurrencyLimit)
            .Select(index => (IMultiplexerSubscriber) new MultiplexerSubscriber(
                _messageDispatcher,
                $"{settings.Name}-subscriber-{index}",
                logger,
                rateLimiter,
                flow,
                TimeProvider))
            .ToList();
    }
}
