using JustSaying.AwsTools.MessageHandling;
using JustSaying.AwsTools.MessageHandling.Dispatch;
using JustSaying.Messaging.Channels.Dispatch;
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
        var multiplexer = CreateMultiplexer(settings.MultiplexerCapacity);
        ICollection<IMessageReceiveBuffer> receiveBuffers = CreateBuffers(receiveMiddleware, settings);

        IRateLimiter rateLimiter = settings.ConcurrencyLimitType == ConcurrencyLimitType.MessagesPerSecond
            ? new TokenBucketRateLimiter(settings.ConcurrencyLimit, TimeSpan.FromSeconds(1), TimeProvider)
            : null;

        ICollection<IMultiplexerSubscriber> subscribers = CreateSubscribers(settings, rateLimiter);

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
            _loggerFactory.CreateLogger<SubscriptionGroup>());
    }

    private List<IMessageReceiveBuffer> CreateBuffers(
        ReceiveMiddleware receiveMiddleware,
        SubscriptionGroupSettings subscriptionGroupSettings)
    {
        List<IMessageReceiveBuffer> buffers = [];

        var logger = _loggerFactory.CreateLogger<MessageReceiveBuffer>();

        foreach (SqsSource queue in subscriptionGroupSettings.QueueSources)
        {
            var buffer = new MessageReceiveBuffer(
                subscriptionGroupSettings.Prefetch,
                subscriptionGroupSettings.BufferSize,
                subscriptionGroupSettings.ReceiveBufferReadTimeout,
                subscriptionGroupSettings.ReceiveMessagesWaitTime,
                queue,
                receiveMiddleware,
                _messageReceivePauseSignal,
                _monitor,
                logger,
                TimeProvider);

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

    private List<IMultiplexerSubscriber> CreateSubscribers(SubscriptionGroupSettings settings, IRateLimiter rateLimiter)
    {
        var logger = _loggerFactory.CreateLogger<MultiplexerSubscriber>();

        return Enumerable.Range(0, settings.ConcurrencyLimit)
            .Select(index => (IMultiplexerSubscriber) new MultiplexerSubscriber(
                _messageDispatcher,
                $"{settings.Name}-subscriber-{index}",
                logger,
                rateLimiter))
            .ToList();
    }
}
