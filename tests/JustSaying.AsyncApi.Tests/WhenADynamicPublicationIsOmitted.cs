using System.Text.Json;
using JustSaying.AwsTools;
using JustSaying.Fluent;
using JustSaying.TestingFramework;
using LocalSqsSnsMessaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace JustSaying.AsyncApi.Tests;

/// <summary>
/// A publication with a dynamic destination is left out of the document, so nothing about its
/// messages (their content type, schemas or schema warnings) may leak into what is documented.
/// </summary>
public class WhenADynamicPublicationIsOmitted
{
    private const string OrderPlacedType = "com.example.orders.placed";

    public sealed class OrderPlaced
    {
        public string OrderId { get; set; }
    }

    public sealed class OrderShipped
    {
        public int OrderId { get; set; }

        public OrderShipped Previous { get; set; }
    }

    private sealed class CapturingLogger : ILogger<AsyncApiDocumentGenerator>
    {
        public List<string> Warnings { get; } = [];

        public List<int> EventIds { get; } = [];

        public IDisposable BeginScope<TState>(TState state) => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
                EventIds.Add(eventId.Id);
            }
        }
    }

    private static async Task<JsonDocument> GenerateAsync(CapturingLogger logger)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ILogger<AsyncApiDocumentGenerator>>(logger);
        services.AddSingleton<IAwsClientFactory>(new LocalAwsClientFactory(new InMemoryAwsBus()));
        services.AddJustSayingCloudEvents((options) => options.Source = new Uri("https://orders.example.com/"));
        services.AddJustSaying((config) =>
        {
            config.Messaging((x) => x.WithRegion("eu-west-1"));
            config.Publications((x) =>
            {
                x.WithCloudEventTopic<OrderPlaced>(OrderPlacedType);

                // Plain JSON, recursive, and published to a topic named per message.
                x.WithTopic<OrderShipped>((t) => t.WithTopicName((m) => $"shipped-{m.OrderId % 4}"));
            });
        });
        services.AddJustSayingAsyncApi();

        var provider = services.BuildServiceProvider().GetRequiredService<IAsyncApiDocumentProvider>();
        using var writer = new StringWriter();
        await provider.GenerateAsync(provider.GetDocumentNames()[0], writer);
        return JsonDocument.Parse(writer.ToString());
    }

    [Test]
    public async Task TheDefaultContentTypeReflectsOnlyTheDocumentedMessages()
    {
        using var document = await GenerateAsync(new CapturingLogger());

        await Assert.That(document.RootElement.GetProperty("defaultContentType").GetString()).IsEqualTo("application/cloudevents+json");
    }

    [Test]
    public async Task ItsPayloadSchemasAreNotAddedToTheComponents()
    {
        using var document = await GenerateAsync(new CapturingLogger());

        bool hasSchemas = document.RootElement.TryGetProperty("components", out var components)
            && components.TryGetProperty("schemas", out var schemas)
            && schemas.TryGetProperty(nameof(OrderShipped), out _);
        await Assert.That(hasSchemas).IsFalse();
    }

    [Test]
    public async Task OnlyTheOmissionIsWarnedAbout()
    {
        var logger = new CapturingLogger();
        using var document = await GenerateAsync(logger);

        await Assert.That(logger.EventIds).IsEquivalentTo([102]);
        await Assert.That(logger.Warnings[0]).StartsWith($"Publication of {nameof(OrderShipped)} uses a dynamic destination");
    }

    [Test]
    public async Task ACloudEventIsNamedByItsDataType()
    {
        var logger = new CapturingLogger();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ILogger<AsyncApiDocumentGenerator>>(logger);
        services.AddSingleton<IAwsClientFactory>(new LocalAwsClientFactory(new InMemoryAwsBus()));
        services.AddJustSayingCloudEvents((options) => options.Source = new Uri("https://orders.example.com/"));
        services.AddJustSaying((config) =>
        {
            config.Messaging((x) => x.WithRegion("eu-west-1"));
            config.Publications((x) => x.WithCloudEventTopic<OrderPlaced>(
                OrderPlacedType,
                configure: (t) => t.WithTopicName((m) => $"placed-{m.OrderId}")));
        });
        services.AddJustSayingAsyncApi();

        var provider = services.BuildServiceProvider().GetRequiredService<IAsyncApiDocumentProvider>();
        using var writer = new StringWriter();
        await provider.GenerateAsync(provider.GetDocumentNames()[0], writer);

        await Assert.That(logger.EventIds).Contains(102);
        await Assert.That(logger.Warnings).Contains((warning) => warning.StartsWith($"Publication of {nameof(OrderPlaced)} uses a dynamic destination", StringComparison.Ordinal));
        await Assert.That(logger.Warnings).DoesNotContain((warning) => warning.Contains("CloudEvent<", StringComparison.Ordinal));
    }
}
