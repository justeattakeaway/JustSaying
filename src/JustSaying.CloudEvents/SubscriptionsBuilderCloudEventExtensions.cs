using System.Diagnostics.CodeAnalysis;
using JustSaying.CloudEvents;

namespace JustSaying.Fluent;

/// <summary>
/// CloudEvents extensions for <see cref="SubscriptionsBuilder"/>.
/// </summary>
/// <remarks>
/// Each registration has a counterpart for every shape: a topic (<c>ForCloudEventTopic</c>) or a
/// point-to-point queue (<c>ForCloudEventQueue</c>), with a handler that receives the full
/// <see cref="CloudEvent{T}"/> envelope or, with the <c>Data</c> suffix, just the bare payload; each
/// names its topic and queue by convention or takes a <see cref="TopicDestination"/> /
/// <see cref="QueueDestination"/>. The CloudEvents <c>type</c> can be stated at the registration or
/// omitted, in which case the type mapped via <see cref="CloudEventOptions.MapType{TMessage}"/> is used
/// (as for <c>HandlingCloudEvent&lt;T&gt;()</c>); with neither, the bus fails to build.
/// </remarks>
public static class SubscriptionsBuilderCloudEventExtensions
{
    private const string OptionalParametersJustification =
        "The destination and configure-only overloads deliberately share this name; their parameter types disambiguate every call, and the API is unshipped (v9).";

    /// <summary>
    /// Subscribes to a topic of structured-mode CloudEvents of type <typeparamref name="T"/>, with a
    /// handler that receives the full <see cref="CloudEvent{T}"/> envelope (metadata and extension
    /// attributes) — the subscribe-side counterpart of <c>WithCloudEventTopic&lt;T&gt;</c>. Register a
    /// handler for <c>CloudEvent&lt;T&gt;</c>. The topic and queue are named after the payload type
    /// <typeparamref name="T"/> (not the <see cref="CloudEvent{T}"/> wrapper) by the naming conventions,
    /// so the subscription meets a <c>WithCloudEventTopic&lt;T&gt;</c> publication by default.
    /// </summary>
    /// <typeparam name="T">The type of the <c>data</c> payload.</typeparam>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="type">
    /// The CloudEvents <c>type</c> this subscription reads, or <see langword="null"/> to use the type
    /// mapped via <see cref="CloudEventOptions.MapType{TMessage}"/>. An event of any other <c>type</c>,
    /// or one that isn't a valid CloudEvent, fails handling (and is retried, then dead-lettered).
    /// </param>
    /// <param name="configure">
    /// An optional delegate to configure the subscription, as for <c>ForTopic&lt;T&gt;</c> (topic and queue
    /// names, filter policy, raw delivery, middleware, …).
    /// </param>
    /// <returns>The current <see cref="SubscriptionsBuilder"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="type"/> is empty.</exception>
    [SuppressMessage("ApiDesign", "RS0027:API with optional parameter(s) should have the most parameters amongst its public overloads", Justification = OptionalParametersJustification)]
    public static SubscriptionsBuilder ForCloudEventTopic<T>(
        this SubscriptionsBuilder subscriptions,
        string type = null,
        Action<TopicSubscriptionBuilder<CloudEvent<T>>> configure = null)
        where T : class
        => subscriptions.ForCloudEventTopic(TopicDestination.ByConvention(), type, configure);

    /// <summary>
    /// Subscribes to a topic of structured-mode CloudEvents of type <typeparamref name="T"/>, mapped via
    /// <see cref="CloudEventOptions.MapType{TMessage}"/>, with a handler that receives the full
    /// <see cref="CloudEvent{T}"/> envelope. See
    /// <see cref="ForCloudEventTopic{T}(SubscriptionsBuilder, string, Action{TopicSubscriptionBuilder{CloudEvent{T}}})"/>.
    /// </summary>
    /// <typeparam name="T">The type of the <c>data</c> payload.</typeparam>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="configure">A delegate to configure the subscription, as for <c>ForTopic&lt;T&gt;</c>.</param>
    /// <returns>The current <see cref="SubscriptionsBuilder"/>.</returns>
    public static SubscriptionsBuilder ForCloudEventTopic<T>(
        this SubscriptionsBuilder subscriptions,
        Action<TopicSubscriptionBuilder<CloudEvent<T>>> configure)
        where T : class
        => subscriptions.ForCloudEventTopic(TopicDestination.ByConvention(), null, configure);

    /// <summary>
    /// Subscribes to a topic described by a <see cref="TopicDestination"/> — named, or by convention after
    /// <typeparamref name="T"/> — of structured-mode CloudEvents of type <typeparamref name="T"/>, mapped
    /// via <see cref="CloudEventOptions.MapType{TMessage}"/>, with a handler that receives the full
    /// <see cref="CloudEvent{T}"/> envelope. See
    /// <see cref="ForCloudEventTopic{T}(SubscriptionsBuilder, string, Action{TopicSubscriptionBuilder{CloudEvent{T}}})"/>.
    /// </summary>
    /// <typeparam name="T">The type of the <c>data</c> payload.</typeparam>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="topic">The topic to subscribe to.</param>
    /// <returns>The current <see cref="SubscriptionsBuilder"/>.</returns>
    public static SubscriptionsBuilder ForCloudEventTopic<T>(
        this SubscriptionsBuilder subscriptions,
        TopicDestination topic)
        where T : class
        => subscriptions.ForCloudEventTopic<T>(topic, null, null);

    /// <inheritdoc cref="ForCloudEventTopic{T}(SubscriptionsBuilder, TopicDestination)"/>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="topic">The topic to subscribe to.</param>
    /// <param name="type">The CloudEvents <c>type</c> this subscription reads.</param>
    public static SubscriptionsBuilder ForCloudEventTopic<T>(
        this SubscriptionsBuilder subscriptions,
        TopicDestination topic,
        string type)
        where T : class
        => subscriptions.ForCloudEventTopic<T>(topic, type, null);

    /// <inheritdoc cref="ForCloudEventTopic{T}(SubscriptionsBuilder, TopicDestination)"/>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="topic">The topic to subscribe to.</param>
    /// <param name="configure">A delegate to configure the subscription, as for <c>ForTopic&lt;T&gt;</c>.</param>
    public static SubscriptionsBuilder ForCloudEventTopic<T>(
        this SubscriptionsBuilder subscriptions,
        TopicDestination topic,
        Action<TopicSubscriptionBuilder<CloudEvent<T>>> configure)
        where T : class
        => subscriptions.ForCloudEventTopic(topic, null, configure);

    /// <inheritdoc cref="ForCloudEventTopic{T}(SubscriptionsBuilder, TopicDestination)"/>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="topic">The topic to subscribe to.</param>
    /// <param name="type">
    /// The CloudEvents <c>type</c> this subscription reads, or <see langword="null"/> to use the type
    /// mapped via <see cref="CloudEventOptions.MapType{TMessage}"/>.
    /// </param>
    /// <param name="configure">An optional delegate to configure the subscription, as for <c>ForTopic&lt;T&gt;</c>.</param>
    public static SubscriptionsBuilder ForCloudEventTopic<T>(
        this SubscriptionsBuilder subscriptions,
        TopicDestination topic,
        string type,
        Action<TopicSubscriptionBuilder<CloudEvent<T>>> configure)
        where T : class
    {
        if (subscriptions is null) throw new ArgumentNullException(nameof(subscriptions));
        if (topic is null) throw new ArgumentNullException(nameof(topic));
        ValidateType(type);

        return subscriptions.ForTopic<CloudEvent<T>>(topic, builder =>
        {
            // Applied only when no name is set (by the destination or the configure callback).
            builder.TopicNameResolver = convention => convention.TopicName<T>();
            builder.QueueNameResolver = convention => convention.QueueName<T>();
            builder.SerializerOverride = resolver =>
            {
                var factory = resolver.ResolveCloudEventSerializationFactory();
                return factory.GetEnvelopeSerializer<T>(type ?? factory.GetCloudEventType<T>(nameof(ForCloudEventTopic)));
            };
            builder.MultiTypeHandlingCall = SubscribedMessageType.FormatCall(nameof(MultiTypeQueueSubscriptionCloudEventExtensions.HandlingCloudEvent), typeof(T), type);

            configure?.Invoke(builder);
        });
    }

    /// <summary>
    /// Subscribes to a topic of structured-mode CloudEvents of type <typeparamref name="T"/>, with a
    /// handler that receives the bare <c>data</c> payload — the envelope is stripped before dispatch,
    /// so the handler is a plain <c>IHandlerAsync&lt;T&gt;</c>. The topic and queue are named after
    /// <typeparamref name="T"/> by the naming conventions, so the subscription meets a
    /// <c>WithCloudEventTopic&lt;T&gt;</c> publication by default. Use
    /// <c>ForCloudEventTopic&lt;T&gt;</c> instead when the handler wants the envelope.
    /// </summary>
    /// <typeparam name="T">The type of the <c>data</c> payload the handler receives.</typeparam>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="type">
    /// The CloudEvents <c>type</c> this subscription reads, or <see langword="null"/> to use the type
    /// mapped via <see cref="CloudEventOptions.MapType{TMessage}"/>.
    /// </param>
    /// <param name="configure">
    /// An optional delegate to configure the subscription, as for <c>ForTopic&lt;T&gt;</c> (topic and queue
    /// names, filter policy, raw delivery, middleware, …).
    /// </param>
    /// <returns>The current <see cref="SubscriptionsBuilder"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="type"/> is empty.</exception>
    [SuppressMessage("ApiDesign", "RS0027:API with optional parameter(s) should have the most parameters amongst its public overloads", Justification = OptionalParametersJustification)]
    public static SubscriptionsBuilder ForCloudEventTopicData<T>(
        this SubscriptionsBuilder subscriptions,
        string type = null,
        Action<TopicSubscriptionBuilder<T>> configure = null)
        where T : class
        => subscriptions.ForCloudEventTopicData(TopicDestination.ByConvention(), type, configure);

    /// <summary>
    /// Subscribes to a topic of structured-mode CloudEvents of type <typeparamref name="T"/>, mapped via
    /// <see cref="CloudEventOptions.MapType{TMessage}"/>, with a handler that receives the bare
    /// <c>data</c> payload. See
    /// <see cref="ForCloudEventTopicData{T}(SubscriptionsBuilder, string, Action{TopicSubscriptionBuilder{T}})"/>.
    /// </summary>
    /// <typeparam name="T">The type of the <c>data</c> payload the handler receives.</typeparam>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="configure">A delegate to configure the subscription, as for <c>ForTopic&lt;T&gt;</c>.</param>
    /// <returns>The current <see cref="SubscriptionsBuilder"/>.</returns>
    public static SubscriptionsBuilder ForCloudEventTopicData<T>(
        this SubscriptionsBuilder subscriptions,
        Action<TopicSubscriptionBuilder<T>> configure)
        where T : class
        => subscriptions.ForCloudEventTopicData(TopicDestination.ByConvention(), null, configure);

    /// <summary>
    /// Subscribes to a topic described by a <see cref="TopicDestination"/> — named, or by convention after
    /// <typeparamref name="T"/> — of structured-mode CloudEvents of type <typeparamref name="T"/>, mapped
    /// via <see cref="CloudEventOptions.MapType{TMessage}"/>, with a handler that receives the bare
    /// <c>data</c> payload. See
    /// <see cref="ForCloudEventTopicData{T}(SubscriptionsBuilder, string, Action{TopicSubscriptionBuilder{T}})"/>.
    /// </summary>
    /// <typeparam name="T">The type of the <c>data</c> payload the handler receives.</typeparam>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="topic">The topic to subscribe to.</param>
    /// <returns>The current <see cref="SubscriptionsBuilder"/>.</returns>
    public static SubscriptionsBuilder ForCloudEventTopicData<T>(
        this SubscriptionsBuilder subscriptions,
        TopicDestination topic)
        where T : class
        => subscriptions.ForCloudEventTopicData<T>(topic, null, null);

    /// <inheritdoc cref="ForCloudEventTopicData{T}(SubscriptionsBuilder, TopicDestination)"/>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="topic">The topic to subscribe to.</param>
    /// <param name="type">The CloudEvents <c>type</c> this subscription reads.</param>
    public static SubscriptionsBuilder ForCloudEventTopicData<T>(
        this SubscriptionsBuilder subscriptions,
        TopicDestination topic,
        string type)
        where T : class
        => subscriptions.ForCloudEventTopicData<T>(topic, type, null);

    /// <inheritdoc cref="ForCloudEventTopicData{T}(SubscriptionsBuilder, TopicDestination)"/>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="topic">The topic to subscribe to.</param>
    /// <param name="configure">A delegate to configure the subscription, as for <c>ForTopic&lt;T&gt;</c>.</param>
    public static SubscriptionsBuilder ForCloudEventTopicData<T>(
        this SubscriptionsBuilder subscriptions,
        TopicDestination topic,
        Action<TopicSubscriptionBuilder<T>> configure)
        where T : class
        => subscriptions.ForCloudEventTopicData(topic, null, configure);

    /// <inheritdoc cref="ForCloudEventTopicData{T}(SubscriptionsBuilder, TopicDestination)"/>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="topic">The topic to subscribe to.</param>
    /// <param name="type">
    /// The CloudEvents <c>type</c> this subscription reads, or <see langword="null"/> to use the type
    /// mapped via <see cref="CloudEventOptions.MapType{TMessage}"/>.
    /// </param>
    /// <param name="configure">An optional delegate to configure the subscription, as for <c>ForTopic&lt;T&gt;</c>.</param>
    public static SubscriptionsBuilder ForCloudEventTopicData<T>(
        this SubscriptionsBuilder subscriptions,
        TopicDestination topic,
        string type,
        Action<TopicSubscriptionBuilder<T>> configure)
        where T : class
    {
        if (subscriptions is null) throw new ArgumentNullException(nameof(subscriptions));
        if (topic is null) throw new ArgumentNullException(nameof(topic));
        ValidateType(type);

        return subscriptions.ForTopic<T>(topic, builder =>
        {
            builder.SerializerOverride = resolver =>
            {
                var factory = resolver.ResolveCloudEventSerializationFactory();
                return factory.GetDataOnlySerializer<T>(type ?? factory.GetCloudEventType<T>(nameof(ForCloudEventTopicData)));
            };
            builder.MultiTypeHandlingCall = SubscribedMessageType.FormatCall(nameof(MultiTypeQueueSubscriptionCloudEventExtensions.HandlingCloudEventData), typeof(T), type);

            configure?.Invoke(builder);
        });
    }

    /// <summary>
    /// Subscribes to a point-to-point queue of structured-mode CloudEvents of type
    /// <typeparamref name="T"/>, with a handler that receives the full <see cref="CloudEvent{T}"/>
    /// envelope — the subscribe-side counterpart of <c>WithCloudEventQueue&lt;T&gt;</c>. Register a
    /// handler for <c>CloudEvent&lt;T&gt;</c>. The queue is named after the payload type
    /// <typeparamref name="T"/> (not the <see cref="CloudEvent{T}"/> wrapper) by the queue naming
    /// convention, so the subscription meets a <c>WithCloudEventQueue&lt;T&gt;</c> publication by default.
    /// To carry several types on one queue, use <c>ForQueue(name, q =&gt; q.HandlingCloudEvent&lt;T&gt;(...))</c>.
    /// </summary>
    /// <typeparam name="T">The type of the <c>data</c> payload.</typeparam>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="type">
    /// The CloudEvents <c>type</c> this subscription reads, or <see langword="null"/> to use the type
    /// mapped via <see cref="CloudEventOptions.MapType{TMessage}"/>. (This is the event type, not the
    /// queue name: name the queue with <see cref="QueueDestination.Named(string)"/>.)
    /// </param>
    /// <param name="configure">
    /// An optional delegate to configure the subscription, as for <c>ForQueue&lt;T&gt;</c> (subscription
    /// group, middleware, …).
    /// </param>
    /// <returns>The current <see cref="SubscriptionsBuilder"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="type"/> is empty.</exception>
    [SuppressMessage("ApiDesign", "RS0027:API with optional parameter(s) should have the most parameters amongst its public overloads", Justification = OptionalParametersJustification)]
    public static SubscriptionsBuilder ForCloudEventQueue<T>(
        this SubscriptionsBuilder subscriptions,
        string type = null,
        Action<QueueSubscriptionBuilder<CloudEvent<T>>> configure = null)
        where T : class
        => subscriptions.ForCloudEventQueue(QueueDestination.ByConvention(), type, configure);

    /// <summary>
    /// Subscribes to a point-to-point queue of structured-mode CloudEvents of type
    /// <typeparamref name="T"/>, mapped via <see cref="CloudEventOptions.MapType{TMessage}"/>, with a
    /// handler that receives the full <see cref="CloudEvent{T}"/> envelope. See
    /// <see cref="ForCloudEventQueue{T}(SubscriptionsBuilder, string, Action{QueueSubscriptionBuilder{CloudEvent{T}}})"/>.
    /// </summary>
    /// <typeparam name="T">The type of the <c>data</c> payload.</typeparam>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="configure">A delegate to configure the subscription, as for <c>ForQueue&lt;T&gt;</c>.</param>
    /// <returns>The current <see cref="SubscriptionsBuilder"/>.</returns>
    public static SubscriptionsBuilder ForCloudEventQueue<T>(
        this SubscriptionsBuilder subscriptions,
        Action<QueueSubscriptionBuilder<CloudEvent<T>>> configure)
        where T : class
        => subscriptions.ForCloudEventQueue(QueueDestination.ByConvention(), null, configure);

    /// <summary>
    /// Subscribes to a queue described by a <see cref="QueueDestination"/> — named, by convention after
    /// <typeparamref name="T"/>, or a pre-existing queue by URL or ARN — of structured-mode CloudEvents
    /// of type <typeparamref name="T"/>, mapped via <see cref="CloudEventOptions.MapType{TMessage}"/>,
    /// with a handler that receives the full <see cref="CloudEvent{T}"/> envelope. See
    /// <see cref="ForCloudEventQueue{T}(SubscriptionsBuilder, string, Action{QueueSubscriptionBuilder{CloudEvent{T}}})"/>.
    /// </summary>
    /// <typeparam name="T">The type of the <c>data</c> payload.</typeparam>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="destination">The queue to subscribe to.</param>
    /// <returns>The current <see cref="SubscriptionsBuilder"/>.</returns>
    public static SubscriptionsBuilder ForCloudEventQueue<T>(
        this SubscriptionsBuilder subscriptions,
        QueueDestination destination)
        where T : class
        => subscriptions.ForCloudEventQueue<T>(destination, null, null);

    /// <inheritdoc cref="ForCloudEventQueue{T}(SubscriptionsBuilder, QueueDestination)"/>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="destination">The queue to subscribe to.</param>
    /// <param name="type">The CloudEvents <c>type</c> this subscription reads.</param>
    public static SubscriptionsBuilder ForCloudEventQueue<T>(
        this SubscriptionsBuilder subscriptions,
        QueueDestination destination,
        string type)
        where T : class
        => subscriptions.ForCloudEventQueue<T>(destination, type, null);

    /// <inheritdoc cref="ForCloudEventQueue{T}(SubscriptionsBuilder, QueueDestination)"/>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="destination">The queue to subscribe to.</param>
    /// <param name="configure">A delegate to configure the subscription, as for <c>ForQueue&lt;T&gt;</c>.</param>
    public static SubscriptionsBuilder ForCloudEventQueue<T>(
        this SubscriptionsBuilder subscriptions,
        QueueDestination destination,
        Action<QueueSubscriptionBuilder<CloudEvent<T>>> configure)
        where T : class
        => subscriptions.ForCloudEventQueue(destination, null, configure);

    /// <inheritdoc cref="ForCloudEventQueue{T}(SubscriptionsBuilder, QueueDestination)"/>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="destination">The queue to subscribe to.</param>
    /// <param name="type">
    /// The CloudEvents <c>type</c> this subscription reads, or <see langword="null"/> to use the type
    /// mapped via <see cref="CloudEventOptions.MapType{TMessage}"/>.
    /// </param>
    /// <param name="configure">An optional delegate to configure the subscription, as for <c>ForQueue&lt;T&gt;</c>.</param>
    public static SubscriptionsBuilder ForCloudEventQueue<T>(
        this SubscriptionsBuilder subscriptions,
        QueueDestination destination,
        string type,
        Action<QueueSubscriptionBuilder<CloudEvent<T>>> configure)
        where T : class
    {
        if (subscriptions is null) throw new ArgumentNullException(nameof(subscriptions));
        if (destination is null) throw new ArgumentNullException(nameof(destination));
        ValidateType(type);

        return subscriptions.ForQueue<CloudEvent<T>>(destination, builder =>
        {
            // Applied only when no name is set (by the destination or the configure callback).
            builder.QueueNameResolver = convention => convention.QueueName<T>();
            builder.SerializerOverride = resolver =>
            {
                var factory = resolver.ResolveCloudEventSerializationFactory();
                return factory.GetEnvelopeSerializer<T>(type ?? factory.GetCloudEventType<T>(nameof(ForCloudEventQueue)));
            };
            builder.MultiTypeHandlingCall = SubscribedMessageType.FormatCall(nameof(MultiTypeQueueSubscriptionCloudEventExtensions.HandlingCloudEvent), typeof(T), type);

            configure?.Invoke(builder);
        });
    }

    /// <summary>
    /// Subscribes to a point-to-point queue of structured-mode CloudEvents of type
    /// <typeparamref name="T"/>, with a handler that receives the bare <c>data</c> payload — the
    /// envelope is stripped before dispatch, so the handler is a plain <c>IHandlerAsync&lt;T&gt;</c>.
    /// The queue is named after <typeparamref name="T"/> by the queue naming convention, so the
    /// subscription meets a <c>WithCloudEventQueue&lt;T&gt;</c> publication by default. Use
    /// <c>ForCloudEventQueue&lt;T&gt;</c> instead when the handler wants the envelope.
    /// </summary>
    /// <typeparam name="T">The type of the <c>data</c> payload the handler receives.</typeparam>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="type">
    /// The CloudEvents <c>type</c> this subscription reads, or <see langword="null"/> to use the type
    /// mapped via <see cref="CloudEventOptions.MapType{TMessage}"/>. (This is the event type, not the
    /// queue name: name the queue with <see cref="QueueDestination.Named(string)"/>.)
    /// </param>
    /// <param name="configure">
    /// An optional delegate to configure the subscription, as for <c>ForQueue&lt;T&gt;</c> (subscription
    /// group, middleware, …).
    /// </param>
    /// <returns>The current <see cref="SubscriptionsBuilder"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="type"/> is empty.</exception>
    [SuppressMessage("ApiDesign", "RS0027:API with optional parameter(s) should have the most parameters amongst its public overloads", Justification = OptionalParametersJustification)]
    public static SubscriptionsBuilder ForCloudEventQueueData<T>(
        this SubscriptionsBuilder subscriptions,
        string type = null,
        Action<QueueSubscriptionBuilder<T>> configure = null)
        where T : class
        => subscriptions.ForCloudEventQueueData(QueueDestination.ByConvention(), type, configure);

    /// <summary>
    /// Subscribes to a point-to-point queue of structured-mode CloudEvents of type
    /// <typeparamref name="T"/>, mapped via <see cref="CloudEventOptions.MapType{TMessage}"/>, with a
    /// handler that receives the bare <c>data</c> payload. See
    /// <see cref="ForCloudEventQueueData{T}(SubscriptionsBuilder, string, Action{QueueSubscriptionBuilder{T}})"/>.
    /// </summary>
    /// <typeparam name="T">The type of the <c>data</c> payload the handler receives.</typeparam>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="configure">A delegate to configure the subscription, as for <c>ForQueue&lt;T&gt;</c>.</param>
    /// <returns>The current <see cref="SubscriptionsBuilder"/>.</returns>
    public static SubscriptionsBuilder ForCloudEventQueueData<T>(
        this SubscriptionsBuilder subscriptions,
        Action<QueueSubscriptionBuilder<T>> configure)
        where T : class
        => subscriptions.ForCloudEventQueueData(QueueDestination.ByConvention(), null, configure);

    /// <summary>
    /// Subscribes to a queue described by a <see cref="QueueDestination"/> — named, by convention after
    /// <typeparamref name="T"/>, or a pre-existing queue by URL or ARN — of structured-mode CloudEvents
    /// of type <typeparamref name="T"/>, mapped via <see cref="CloudEventOptions.MapType{TMessage}"/>,
    /// with a handler that receives the bare <c>data</c> payload. See
    /// <see cref="ForCloudEventQueueData{T}(SubscriptionsBuilder, string, Action{QueueSubscriptionBuilder{T}})"/>.
    /// </summary>
    /// <typeparam name="T">The type of the <c>data</c> payload the handler receives.</typeparam>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="destination">The queue to subscribe to.</param>
    /// <returns>The current <see cref="SubscriptionsBuilder"/>.</returns>
    public static SubscriptionsBuilder ForCloudEventQueueData<T>(
        this SubscriptionsBuilder subscriptions,
        QueueDestination destination)
        where T : class
        => subscriptions.ForCloudEventQueueData<T>(destination, null, null);

    /// <inheritdoc cref="ForCloudEventQueueData{T}(SubscriptionsBuilder, QueueDestination)"/>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="destination">The queue to subscribe to.</param>
    /// <param name="type">The CloudEvents <c>type</c> this subscription reads.</param>
    public static SubscriptionsBuilder ForCloudEventQueueData<T>(
        this SubscriptionsBuilder subscriptions,
        QueueDestination destination,
        string type)
        where T : class
        => subscriptions.ForCloudEventQueueData<T>(destination, type, null);

    /// <inheritdoc cref="ForCloudEventQueueData{T}(SubscriptionsBuilder, QueueDestination)"/>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="destination">The queue to subscribe to.</param>
    /// <param name="configure">A delegate to configure the subscription, as for <c>ForQueue&lt;T&gt;</c>.</param>
    public static SubscriptionsBuilder ForCloudEventQueueData<T>(
        this SubscriptionsBuilder subscriptions,
        QueueDestination destination,
        Action<QueueSubscriptionBuilder<T>> configure)
        where T : class
        => subscriptions.ForCloudEventQueueData(destination, null, configure);

    /// <inheritdoc cref="ForCloudEventQueueData{T}(SubscriptionsBuilder, QueueDestination)"/>
    /// <param name="subscriptions">The subscriptions builder.</param>
    /// <param name="destination">The queue to subscribe to.</param>
    /// <param name="type">
    /// The CloudEvents <c>type</c> this subscription reads, or <see langword="null"/> to use the type
    /// mapped via <see cref="CloudEventOptions.MapType{TMessage}"/>.
    /// </param>
    /// <param name="configure">An optional delegate to configure the subscription, as for <c>ForQueue&lt;T&gt;</c>.</param>
    public static SubscriptionsBuilder ForCloudEventQueueData<T>(
        this SubscriptionsBuilder subscriptions,
        QueueDestination destination,
        string type,
        Action<QueueSubscriptionBuilder<T>> configure)
        where T : class
    {
        if (subscriptions is null) throw new ArgumentNullException(nameof(subscriptions));
        if (destination is null) throw new ArgumentNullException(nameof(destination));
        ValidateType(type);

        return subscriptions.ForQueue<T>(destination, builder =>
        {
            builder.SerializerOverride = resolver =>
            {
                var factory = resolver.ResolveCloudEventSerializationFactory();
                return factory.GetDataOnlySerializer<T>(type ?? factory.GetCloudEventType<T>(nameof(ForCloudEventQueueData)));
            };
            builder.MultiTypeHandlingCall = SubscribedMessageType.FormatCall(nameof(MultiTypeQueueSubscriptionCloudEventExtensions.HandlingCloudEventData), typeof(T), type);

            configure?.Invoke(builder);
        });
    }

    // null means "use the mapped type"; an explicit empty type is a mistake rather than a fallback.
    private static void ValidateType(string type)
    {
        if (type is { Length: 0 }) throw new ArgumentException("Parameter cannot be empty; pass null to use the type mapped via CloudEventOptions.MapType<T>(...).", nameof(type));
    }
}
