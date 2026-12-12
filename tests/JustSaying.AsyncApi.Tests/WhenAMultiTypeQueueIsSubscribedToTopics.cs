using System.Text.Json;
using JustSaying.AwsTools;
using JustSaying.Fluent;
using JustSaying.Messaging.MessageHandling;
using JustSaying.TestingFramework;
using LocalSqsSnsMessaging;
using Microsoft.Extensions.DependencyInjection;

namespace JustSaying.AsyncApi.Tests;

/// <summary>
/// A multi-type queue subscribed to SNS topics receives SNS notifications, not JustSaying's queue
/// envelope, so the document must describe it as a topic subscription.
/// </summary>
public class WhenAMultiTypeQueueIsSubscribedToTopics
{
    public sealed class OrderPlaced
    {
        public string OrderId { get; set; }
    }

    public sealed class OrderCancelled
    {
        public string OrderId { get; set; }
    }

    public sealed class OrderPlacedHandler : IHandlerAsync<OrderPlaced>
    {
        public Task<bool> Handle(OrderPlaced message) => Task.FromResult(true);
    }

    public sealed class OrderCancelledHandler : IHandlerAsync<OrderCancelled>
    {
        public Task<bool> Handle(OrderCancelled message) => Task.FromResult(true);
    }

    private static async Task<JsonDocument> GenerateAsync(params string[] topics)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IAwsClientFactory>(new LocalAwsClientFactory(new InMemoryAwsBus()));
        services.AddJustSaying((config) =>
        {
            config.Messaging((x) => x.WithRegion("eu-west-1"));
            config.Subscriptions((x) => x.ForQueue("orders", (q) =>
            {
                foreach (var topic in topics)
                {
                    q.SubscribeToTopic(TopicDestination.Named(topic));
                }

                q.Handling<OrderPlaced>().Handling<OrderCancelled>();
            }));
        });
        services.AddJustSayingHandler<OrderPlaced, OrderPlacedHandler>();
        services.AddJustSayingHandler<OrderCancelled, OrderCancelledHandler>();
        services.AddJustSayingAsyncApi();

        var provider = services.BuildServiceProvider().GetRequiredService<IAsyncApiDocumentProvider>();
        using var writer = new StringWriter();
        await provider.GenerateAsync(provider.GetDocumentNames()[0], writer);
        return JsonDocument.Parse(writer.ToString());
    }

    [Test]
    public async Task TheChannelNamesTheSubscribedTopic()
    {
        using var document = await GenerateAsync("order-events");

        var channel = document.RootElement.GetProperty("channels").GetProperty("orders");
        await Assert.That(channel.GetProperty("description").GetString())
            .IsEqualTo("The orders SQS queue, subscribed to the order-events SNS topic.");
    }

    [Test]
    public async Task TheChannelNamesEverySubscribedTopic()
    {
        using var document = await GenerateAsync("placed", "cancelled", "amended");

        var channel = document.RootElement.GetProperty("channels").GetProperty("orders");
        await Assert.That(channel.GetProperty("description").GetString())
            .IsEqualTo("The orders SQS queue, subscribed to the placed, cancelled and amended SNS topics.");
    }

    [Test]
    public async Task AConsumeOnlyApplicationDocumentsTheSnsServer()
    {
        using var document = await GenerateAsync("placed", "cancelled");

        var servers = document.RootElement.GetProperty("servers");
        await Assert.That(servers.TryGetProperty("sns", out var sns)).IsTrue();
        await Assert.That(sns.GetProperty("host").GetString()).IsEqualTo("sns.eu-west-1.amazonaws.com");
        await Assert.That(servers.TryGetProperty("sqs", out _)).IsTrue();
    }

    [Test]
    public async Task TheOperationDescribesTheSnsNotificationEnvelope()
    {
        using var document = await GenerateAsync("placed", "cancelled");

        var description = document.RootElement.GetProperty("operations").GetProperty("receive-orders").GetProperty("description").GetString();
        await Assert.That(description).Contains("The topic subscriptions do not use raw message delivery");
        await Assert.That(description).Contains("Amazon SNS notification envelope");
        await Assert.That(description).DoesNotContain("queue envelope");
    }

    [Test]
    public async Task ASingleTopicOperationDescribesOneSubscription()
    {
        using var document = await GenerateAsync("order-events");

        var description = document.RootElement.GetProperty("operations").GetProperty("receive-orders").GetProperty("description").GetString();
        await Assert.That(description).StartsWith("The topic subscription does not use raw message delivery");
    }

    [Test]
    public async Task AMultiTypeQueueWithoutTopicsIsStillPointToPoint()
    {
        using var document = await GenerateAsync();
        var root = document.RootElement;

        await Assert.That(root.GetProperty("channels").GetProperty("orders").GetProperty("description").GetString())
            .IsEqualTo("The orders SQS queue.");
        await Assert.That(root.GetProperty("servers").TryGetProperty("sns", out _)).IsFalse();

        var description = root.GetProperty("operations").GetProperty("receive-orders").GetProperty("description").GetString();
        await Assert.That(description).Contains("queue envelope");
        await Assert.That(description).DoesNotContain("notification envelope");
    }
}
