namespace JustSaying.CloudEvents.Tests;

/// <summary>
/// A <see cref="CloudEvent{T}"/> is validated once, when it is constructed, so what it holds can't be
/// changed afterwards to get past that validation: its extensions are a read-only copy, an extension
/// can't be <see langword="null"/>, and its <c>datacontenttype</c> must be JSON, as for
/// <see cref="CloudEventOptions.DataContentType"/>.
/// </summary>
public class WhenGuardingACloudEventEnvelope
{
    private const string OrderPlacedType = "com.example.orders.order.placed";

    private sealed class OrderPlaced
    {
        public string OrderId { get; set; }
    }

    [Test]
    public async Task Changing_The_Callers_Dictionary_Does_Not_Change_The_Event()
    {
        var extensions = new Dictionary<string, string> { ["tenantid"] = "acme" };
        var cloudEvent = new CloudEvent<OrderPlaced>(new OrderPlaced(), extensions: extensions);

        extensions["tenantid"] = "changed";
        extensions["Not-Valid"] = "added after validation";
        extensions["nulled"] = null;

        await Assert.That(cloudEvent.Extensions.Count).IsEqualTo(1);
        await Assert.That(cloudEvent.Extensions["tenantid"]).IsEqualTo("acme");
    }

    [Test]
    public async Task The_Extensions_Cannot_Be_Mutated_Through_A_Cast()
    {
        var cloudEvent = new CloudEvent<OrderPlaced>(
            new OrderPlaced(),
            extensions: new Dictionary<string, string> { ["tenantid"] = "acme" });

        await Assert.That(() => ((IDictionary<string, string>)cloudEvent.Extensions).Add("Not-Valid", "x"))
            .Throws<NotSupportedException>();
    }

    [Test]
    public async Task An_Event_Without_Extensions_Has_An_Empty_Read_Only_Set()
    {
        var withNone = new CloudEvent<OrderPlaced>(new OrderPlaced());
        var withEmpty = new CloudEvent<OrderPlaced>(new OrderPlaced(), extensions: new Dictionary<string, string>());

        await Assert.That(withNone.Extensions.Count).IsEqualTo(0);
        await Assert.That(withEmpty.Extensions.Count).IsEqualTo(0);
        await Assert.That(() => ((IDictionary<string, string>)withNone.Extensions).Add("tenantid", "x"))
            .Throws<NotSupportedException>();
    }

    [Test]
    public async Task A_Null_Extension_Value_Is_Rejected()
    {
        var exception = await Assert.That(() => new CloudEvent<OrderPlaced>(
                new OrderPlaced(),
                extensions: new Dictionary<string, string> { ["tenantid"] = null }))
            .Throws<ArgumentException>();

        await Assert.That(exception!.ParamName).IsEqualTo("extensions");
        await Assert.That(exception.Message).Contains("'tenantid'");
    }

    [Test]
    [Arguments("text/plain")]
    [Arguments("application/xml")]
    [Arguments("json")]
    [Arguments(" ")]
    public async Task A_Non_Json_Data_Content_Type_Is_Rejected(string dataContentType)
    {
        var exception = await Assert.That(() => new CloudEvent<OrderPlaced>(new OrderPlaced(), dataContentType: dataContentType))
            .Throws<ArgumentException>();

        await Assert.That(exception!.ParamName).IsEqualTo("dataContentType");
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("application/json")]
    [Arguments("text/json")]
    [Arguments("application/cloudevents+json")]
    [Arguments("application/vnd.orders+json; charset=utf-8")]
    public async Task A_Json_Or_Absent_Data_Content_Type_Is_Accepted(string dataContentType)
    {
        var cloudEvent = new CloudEvent<OrderPlaced>(new OrderPlaced(), dataContentType: dataContentType);

        await Assert.That(cloudEvent.DataContentType).IsEqualTo(dataContentType);
    }

    [Test]
    public async Task An_Inbound_Event_Reads_Back_With_Read_Only_Extensions()
    {
        var serializer = new CloudEventEnvelopeBodySerializer<OrderPlaced>(
            new JustSaying.Messaging.MessageSerialization.SystemTextJsonMessageBodySerializer<OrderPlaced>(
                JustSaying.Messaging.MessageSerialization.SystemTextJsonMessageBodySerializer.DefaultJsonSerializerOptions),
            new MessagingConfig().MessageMetadataProvider,
            type: OrderPlacedType);

        var cloudEvent = serializer.Deserialize(
            $$$"""{"specversion":"1.0","id":"1","source":"/orders","type":"{{{OrderPlacedType}}}","tenantid":"acme","data":{"OrderId":"1"}}""");

        await Assert.That(cloudEvent.Extensions["tenantid"]).IsEqualTo("acme");
        await Assert.That(() => ((IDictionary<string, string>)cloudEvent.Extensions).Add("x", "y"))
            .Throws<NotSupportedException>();
    }
}
