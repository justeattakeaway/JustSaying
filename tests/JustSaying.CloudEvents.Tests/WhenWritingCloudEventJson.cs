using System.Text.Json;
using JustSaying.Messaging.MessageSerialization;
using Microsoft.Extensions.DependencyInjection;

namespace JustSaying.CloudEvents.Tests;

/// <summary>
/// The envelope is JSON in a message body, never HTML, so it is written with relaxed escaping: a
/// <c>+json</c> media type, non-ASCII text and HTML-significant characters appear as themselves rather
/// than as <c>\u</c> escapes, while what JSON itself requires (quotes, backslashes, control characters)
/// is still escaped.
/// </summary>
public class WhenWritingCloudEventJson
{
    private const string OrderPlacedType = "com.example.orders.order.placed";
    private const string Awkward = "café <b>&'+ünïcode";

    private sealed class OrderPlaced
    {
        public string OrderId { get; set; }
    }

    private static CloudEventSerializationFactory CreateFactory(string dataContentType = "application/vnd.orders+json")
    {
        var services = new ServiceCollection();
        services.AddSingleton<IMessagingConfig>(new MessagingConfig());
        services.AddJustSayingCloudEvents(options =>
        {
            options.Source = new Uri("/orders", UriKind.Relative);
            options.DataContentType = dataContentType;
            options.MapType<OrderPlaced>(OrderPlacedType);
        });

        return services.BuildServiceProvider().GetRequiredService<CloudEventSerializationFactory>();
    }

    [Test]
    public async Task The_Envelope_Writes_Attributes_Extensions_And_Data_Unescaped()
    {
        var serializer = CreateFactory().GetEnvelopeSerializer<OrderPlaced>(OrderPlacedType);

        var json = serializer.Serialize(new CloudEvent<OrderPlaced>(
            new OrderPlaced { OrderId = Awkward },
            subject: Awkward,
            extensions: new Dictionary<string, string> { ["tenantid"] = Awkward }));

        await Assert.That(json).Contains("\"datacontenttype\":\"application/vnd.orders+json\"");
        await Assert.That(json).Contains($"\"subject\":\"{Awkward}\"");
        await Assert.That(json).Contains($"\"tenantid\":\"{Awkward}\"");
        await Assert.That(json).Contains($"\"OrderId\":\"{Awkward}\"");
        await Assert.That(json).DoesNotContain("\\u");
    }

    [Test]
    public async Task The_Bare_Serializer_Writes_The_Content_Type_And_Data_Unescaped()
    {
        var serializer = CreateFactory().GetSerializer<OrderPlaced>();

        var json = serializer.Serialize(new OrderPlaced { OrderId = Awkward });

        await Assert.That(json).Contains("\"datacontenttype\":\"application/vnd.orders+json\"");
        await Assert.That(json).Contains($"\"OrderId\":\"{Awkward}\"");
        await Assert.That(json).DoesNotContain("\\u");
    }

    [Test]
    public async Task What_Json_Requires_Is_Still_Escaped_And_Round_Trips()
    {
        const string needsEscaping = "quote \" backslash \\ newline \n tab \t";
        var serializer = CreateFactory().GetEnvelopeSerializer<OrderPlaced>(OrderPlacedType);

        var json = serializer.Serialize(new CloudEvent<OrderPlaced>(
            new OrderPlaced { OrderId = needsEscaping },
            subject: needsEscaping,
            extensions: new Dictionary<string, string> { ["note"] = needsEscaping }));

        // The document is valid JSON, and every value reads back exactly.
        using var document = JsonDocument.Parse(json);
        await Assert.That(document.RootElement.GetProperty("subject").GetString()).IsEqualTo(needsEscaping);

        var roundTripped = serializer.Deserialize(json);
        await Assert.That(roundTripped.Subject).IsEqualTo(needsEscaping);
        await Assert.That(roundTripped.Extensions["note"]).IsEqualTo(needsEscaping);
        await Assert.That(roundTripped.Data.OrderId).IsEqualTo(needsEscaping);
    }

    [Test]
    public async Task Data_Escaped_By_The_Data_Serializer_Is_Rewritten_Unescaped()
    {
        // System.Text.Json's own defaults escape HTML-significant and non-ASCII characters in the data
        // JSON; the envelope writer re-encodes the data, so they reach the wire as themselves.
        var strict = new SystemTextJsonSerializationFactory(new JsonSerializerOptions());
        var dataJson = strict.GetSerializer<OrderPlaced>().Serialize(new OrderPlaced { OrderId = Awkward });
        await Assert.That(dataJson).Contains("\\u");

        var services = new ServiceCollection();
        services.AddSingleton<IMessagingConfig>(new MessagingConfig());
        services.AddJustSayingCloudEvents(options =>
        {
            options.Source = new Uri("/orders", UriKind.Relative);
            options.DataSerializationFactory = strict;
        });
        var factory = services.BuildServiceProvider().GetRequiredService<CloudEventSerializationFactory>();

        var json = factory.GetEnvelopeSerializer<OrderPlaced>(OrderPlacedType)
            .Serialize(new CloudEvent<OrderPlaced>(new OrderPlaced { OrderId = Awkward }));

        await Assert.That(json).Contains($"\"OrderId\":\"{Awkward}\"");
        await Assert.That(json).DoesNotContain("\\u");
    }
}
