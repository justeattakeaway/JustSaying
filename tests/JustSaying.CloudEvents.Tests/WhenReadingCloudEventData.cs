using JustSaying.Messaging.MessageSerialization;
using Microsoft.Extensions.DependencyInjection;

namespace JustSaying.CloudEvents.Tests;

/// <summary>
/// Only JSON data can be read into a typed payload, so an event's <c>datacontenttype</c> is checked for
/// inline <c>data</c> as well as for <c>data_base64</c>. An event with no <c>datacontenttype</c> carries
/// JSON (CloudEvents 1.0, JSON format). Both serializers — the envelope and the bare payload — apply the
/// same rule.
/// </summary>
public class WhenReadingCloudEventData
{
    private const string OrderPlacedType = "com.example.orders.order.placed";

    private sealed class OrderPlaced
    {
        public string OrderId { get; set; }
    }

    private static CloudEventSerializationFactory CreateFactory()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IMessagingConfig>(new MessagingConfig());
        services.AddJustSayingCloudEvents();
        return services.BuildServiceProvider().GetRequiredService<CloudEventSerializationFactory>();
    }

    private static IEnumerable<Func<string, OrderPlaced>> Readers()
    {
        var factory = CreateFactory();
        IMessageBodySerializer<CloudEvent<OrderPlaced>> envelope = factory.GetEnvelopeSerializer<OrderPlaced>(OrderPlacedType);
        IMessageBodySerializer<OrderPlaced> data = factory.GetDataOnlySerializer<OrderPlaced>(OrderPlacedType);

        yield return json => envelope.Deserialize(json).Data;
        yield return data.Deserialize;
    }

    private static string Event(string members)
        => $$"""{"specversion":"1.0","id":"evt-1","source":"/orders","type":"{{OrderPlacedType}}"{{members}}}""";

    [Test]
    [Arguments("text/plain")]
    [Arguments("application/xml")]
    [Arguments("application/octet-stream")]
    public async Task Inline_Data_Of_A_Non_Json_Content_Type_Is_Rejected(string dataContentType)
    {
        // The data is a JSON value (a string), but the producer says it isn't JSON data.
        var json = Event($$""","datacontenttype":"{{dataContentType}}","data":"<order id=\"1\"/>" """);

        foreach (var read in Readers())
        {
            var exception = await Assert.That(() => { read(json); }).Throws<InvalidOperationException>();
            await Assert.That(exception!.Message).Contains("'data'");
            await Assert.That(exception.Message).Contains(dataContentType);
        }
    }

    [Test]
    public async Task Inline_Object_Data_Of_A_Non_Json_Content_Type_Is_Rejected()
    {
        var json = Event(""","datacontenttype":"text/plain","data":{"OrderId":"1"}""");

        foreach (var read in Readers())
        {
            await Assert.That(() => { read(json); }).Throws<InvalidOperationException>();
        }
    }

    [Test]
    [Arguments("")]
    [Arguments(""","datacontenttype":"application/json" """)]
    [Arguments(""","datacontenttype":"text/json" """)]
    [Arguments(""","datacontenttype":"application/vnd.orders+json; charset=utf-8" """)]
    [Arguments(""","datacontenttype":null""")]
    public async Task Inline_Data_That_Is_Or_Defaults_To_Json_Is_Read(string contentTypeMember)
    {
        var json = Event(contentTypeMember.TrimEnd() + ""","data":{"OrderId":"order-1"}""");

        foreach (var read in Readers())
        {
            await Assert.That(read(json).OrderId).IsEqualTo("order-1");
        }
    }

    [Test]
    public async Task Base64_Data_Of_A_Non_Json_Content_Type_Is_Still_Rejected()
    {
        var json = Event(""","datacontenttype":"image/png","data_base64":"iVBORw0KGgo=" """);

        foreach (var read in Readers())
        {
            var exception = await Assert.That(() => { read(json); }).Throws<InvalidOperationException>();
            await Assert.That(exception!.Message).Contains("'data_base64'");
        }
    }

    [Test]
    public async Task Base64_Data_That_Is_Not_A_String_Is_Rejected()
    {
        var json = Event(""","datacontenttype":"application/json","data_base64":42""");

        foreach (var read in Readers())
        {
            var exception = await Assert.That(() => { read(json); }).Throws<InvalidOperationException>();
            await Assert.That(exception!.Message).Contains("base64");
        }
    }
}
