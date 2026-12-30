using JustSaying.Fluent;

namespace JustSaying.CloudEvents.Tests;

/// <summary>
/// When two subscriptions share a queue, the error suggests one multi-type subscription that handles
/// every type. A CloudEvents registration must be suggested as its multi-type counterpart
/// (<c>HandlingCloudEvent&lt;T&gt;()</c> or <c>HandlingCloudEventData&lt;T&gt;()</c>), never as
/// <c>Handling&lt;CloudEvent&lt;T&gt;&gt;()</c>, which would read the envelope with the app's own serializer.
/// </summary>
public class WhenSuggestingAFixForASharedQueue
{
    private sealed class OrderPlaced;

    private sealed class ParcelShipped;

    private static SubscribedQueue Owned(SubscribedMessageType type)
        => SubscribedQueue.Owned("eu-west-1", "orders", [type], isMultiType: false, topics: []);

    [Test]
    public async Task A_Plain_Registration_Of_The_Envelope_Is_Suggested_As_HandlingCloudEvent()
    {
        var existing = Owned(new SubscribedMessageType(typeof(ParcelShipped)));
        var conflicting = Owned(new SubscribedMessageType(typeof(CloudEvent<OrderPlaced>)));

        var message = conflicting.GetConflictWith(existing);

        await Assert.That(message).Contains(".Handling<ParcelShipped>().HandlingCloudEvent<OrderPlaced>()");
        await Assert.That(message).DoesNotContain(".Handling<CloudEvent<");
    }

    [Test]
    public async Task A_CloudEvents_Registration_Is_Suggested_As_Registered()
    {
        var existing = Owned(new SubscribedMessageType(typeof(ParcelShipped)));
        var conflicting = Owned(new SubscribedMessageType(
            typeof(OrderPlaced),
            SubscribedMessageType.FormatCall("HandlingCloudEventData", typeof(OrderPlaced), "com.example.order \"placed\"")));

        var message = conflicting.GetConflictWith(existing);

        await Assert.That(message).Contains(""".HandlingCloudEventData<OrderPlaced>("com.example.order \"placed\"")""");
    }

    [Test]
    public async Task A_Type_Registered_Twice_On_A_Multi_Type_Queue_Is_Suggested_Twice_But_Described_Once()
    {
        var multiType = SubscribedQueue.Owned(
            "eu-west-1",
            "orders",
            [
                new SubscribedMessageType(typeof(OrderPlaced), SubscribedMessageType.FormatCall("Handling", typeof(OrderPlaced), null)),
                new SubscribedMessageType(typeof(OrderPlaced), SubscribedMessageType.FormatCall("HandlingCloudEventData", typeof(OrderPlaced), "com.example.order")),
            ],
            isMultiType: true,
            topics: []);
        var conflicting = Owned(new SubscribedMessageType(typeof(ParcelShipped)));

        var message = conflicting.GetConflictWith(multiType);

        await Assert.That(message).Contains("a multi-type subscription ('OrderPlaced')");
        await Assert.That(message).Contains(""".Handling<OrderPlaced>().HandlingCloudEventData<OrderPlaced>("com.example.order").Handling<ParcelShipped>()""");
    }

    [Test]
    public async Task A_Cross_Account_Topic_Is_Suggested_With_Its_Account()
    {
        var existing = SubscribedQueue.Owned(
            "eu-west-1",
            "orders",
            [new SubscribedMessageType(typeof(ParcelShipped))],
            isMultiType: false,
            topics: [new SubscribedTopic("parcels", "123456789012", null)]);
        var conflicting = SubscribedQueue.Owned(
            "eu-west-1",
            "orders",
            [new SubscribedMessageType(typeof(OrderPlaced))],
            isMultiType: false,
            topics: [new SubscribedTopic("orderplaced", "123456789012", typeof(OrderPlaced))]);

        var message = conflicting.GetConflictWith(existing);

        await Assert.That(message).Contains(""".SubscribeToTopic(TopicDestination.Named("parcels"), t => t.WithTopicSourceAccount("123456789012"))""");
        await Assert.That(message).Contains(""".SubscribeToTopic<OrderPlaced>(t => t.WithTopicSourceAccount("123456789012"))""");
    }
}
