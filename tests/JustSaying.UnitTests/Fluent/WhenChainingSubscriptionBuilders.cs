using JustSaying.Fluent;
using JustSaying.Messaging.Middleware;
using JustSaying.TestingFramework;

namespace JustSaying.UnitTests.Fluent;

/// <summary>
/// <c>WithMiddlewareConfiguration</c> returns the concrete builder, so a subscription can be configured
/// further after it; called through <see cref="ISubscriptionBuilder{T}"/>, it configures the same builder.
/// </summary>
public class WhenChainingSubscriptionBuilders
{
    private static readonly Action<HandlerMiddlewareBuilder> Middleware = m => m.UseDefaults<Order>(typeof(object));

    [Test]
    public void A_Topic_Subscription_Can_Be_Configured_After_Its_Middleware()
    {
        var builder = new TopicSubscriptionBuilder<Order>();

        var chained = builder
            .WithMiddlewareConfiguration(Middleware)
            .WithRawMessageDelivery()
            .WithFilterPolicy("{}");

        chained.ShouldBeSameAs(builder);
    }

    [Test]
    public void A_Queue_Subscription_Can_Be_Configured_After_Its_Middleware()
    {
        var builder = new QueueSubscriptionBuilder<Order>();

        var chained = builder
            .WithMiddlewareConfiguration(Middleware)
            .WithRawMessageDelivery()
            .WithSubscriptionGroup("orders");

        chained.ShouldBeSameAs(builder);
    }

    [Test]
    public void The_Interface_Method_Configures_The_Same_Builder()
    {
        ISubscriptionBuilder<Order> topic = new TopicSubscriptionBuilder<Order>();
        ISubscriptionBuilder<Order> queue = new QueueSubscriptionBuilder<Order>();

        topic.WithMiddlewareConfiguration(Middleware).ShouldBeSameAs(topic);
        queue.WithMiddlewareConfiguration(Middleware).ShouldBeSameAs(queue);
    }

    [Test]
    public void The_Fluent_Registrations_Chain_After_Middleware()
    {
        // Compiles only if WithMiddlewareConfiguration returns the concrete builder.
        new MessagingBusBuilder().Subscriptions(s => s
            .ForTopic<Order>(t => t.WithMiddlewareConfiguration(Middleware).WithQueueName("orders"))
            .ForQueue<SimpleMessage>(q => q.WithMiddlewareConfiguration(Middleware).WithQueueName("messages")));
    }
}
