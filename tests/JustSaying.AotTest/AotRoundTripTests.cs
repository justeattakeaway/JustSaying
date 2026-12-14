using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon;
using Amazon.SimpleNotificationService;
using Amazon.SQS;
using JustSaying.AwsTools;
using JustSaying.CloudEvents;
using JustSaying.Messaging;
using JustSaying.Messaging.MessageHandling;
using JustSaying.Messaging.MessageSerialization;
using JustSaying.Models;
using InMemoryAws;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace JustSaying.AotTest;

/// <summary>
/// Exercises JustSaying's full publish -> subscribe -> handle round trip against the
/// in-memory <see cref="InMemoryAwsCloud"/> from InMemoryAws. When this test
/// project is published with <c>PublishAot=true</c> and the resulting native binary
/// is run, a pass proves that the configuration, message-pump, and (source-generated)
/// System.Text.Json serialization paths all survive Native AOT without needing any
/// external AWS services.
/// </summary>
/// <remarks>
/// <c>PublishAot=true</c> also disables reflection-based System.Text.Json in the project's
/// runtimeconfig, so <c>dotnet test</c> on this project reproduces the AOT serializer behaviour
/// under JIT.
/// </remarks>
public sealed class AotRoundTripTests
{
    [Test]
    [Timeout(30_000)]
    public async Task Published_Message_Is_Received_Under_Native_Aot(CancellationToken cancellationToken)
    {
        await using var provider = BuildServiceProvider(new InMemoryAwsCloud(), CreateSerializationFactory());

        var (publisher, _) = await StartAsync(provider, cancellationToken);

        await publisher.PublishAsync(new TestMessage { Content = "hello-aot" }, cancellationToken);

        var received = await provider.GetRequiredService<MessageReceivedSignal<TestMessage>>().Received.Task.WaitAsync(cancellationToken);

        await Assert.That(received.Content).IsEqualTo("hello-aot");
    }

    [Test]
    [Timeout(30_000)]
    public async Task Published_Record_Not_Deriving_From_Message_Is_Received_Under_Native_Aot(CancellationToken cancellationToken)
    {
        await using var provider = BuildServiceProvider(new InMemoryAwsCloud(), CreateSerializationFactory());

        var (publisher, _) = await StartAsync(provider, cancellationToken);

        await publisher.PublishAsync(new OrderPlaced("order-1", OrderStatus.Paid), cancellationToken);

        var received = await provider.GetRequiredService<MessageReceivedSignal<OrderPlaced>>().Received.Task.WaitAsync(cancellationToken);

        await Assert.That(received).IsEqualTo(new OrderPlaced("order-1", OrderStatus.Paid));
    }

    [Test]
    public async Task Enums_Are_Written_As_Strings_Like_Under_Jit()
    {
        // Under JIT the default options write enums as strings; a source-generated context must opt in
        // with UseStringEnumConverter so that JIT and AOT services agree on the wire.
        var serializer = CreateSerializationFactory().GetSerializer<OrderPlaced>();

        var json = serializer.Serialize(new OrderPlaced("order-1", OrderStatus.Paid));

        await Assert.That(json).Contains("\"Status\":\"Paid\"");
        await Assert.That(serializer.Deserialize(json).Status).IsEqualTo(OrderStatus.Paid);

        // Numbers, as written by v8's Newtonsoft default, are still read.
        await Assert.That(serializer.Deserialize("""{"OrderId":"order-1","Status":1}""").Status).IsEqualTo(OrderStatus.Paid);
    }

    [Test]
    public async Task Copying_The_Default_Options_Keeps_Their_Leniency()
    {
        var serializer = CreateSerializationFactory().GetSerializer<TestMessage>();

        var message = serializer.Deserialize("""{"content":"camelCase","tags":["a","b"]}""");

        await Assert.That(message.Content).IsEqualTo("camelCase");
        await Assert.That(string.Join(",", message.Tags)).IsEqualTo("a,b");
        await Assert.That(serializer.Serialize(new TestMessage { Content = "日本語 & <b>" })).Contains("\"Content\":\"日本語 & <b>\"");
    }

    [Test]
    [Timeout(30_000)]
    public async Task Heterogeneous_Batch_Is_Received_Under_Native_Aot(CancellationToken cancellationToken)
    {
        await using var provider = BuildServiceProvider(new InMemoryAwsCloud(), CreateSerializationFactory());

        var (_, batchPublisher) = await StartAsync(provider, cancellationToken);

        await batchPublisher.PublishBatchAsync<object>(
            [new TestMessage { Content = "batched" }, new OrderPlaced("order-2", OrderStatus.New)],
            cancellationToken);

        var message = await provider.GetRequiredService<MessageReceivedSignal<TestMessage>>().Received.Task.WaitAsync(cancellationToken);
        var order = await provider.GetRequiredService<MessageReceivedSignal<OrderPlaced>>().Received.Task.WaitAsync(cancellationToken);

        await Assert.That(message.Content).IsEqualTo("batched");
        await Assert.That(order).IsEqualTo(new OrderPlaced("order-2", OrderStatus.New));
    }

    [Test]
    public async Task A_Message_Type_Missing_From_The_Context_Fails_At_Bus_Build()
    {
        var options = new JsonSerializerOptions(SystemTextJsonMessageBodySerializer.DefaultJsonSerializerOptions)
        {
            TypeInfoResolver = TestMessageOnlySerializerContext.Default,
        };

        await using var provider = BuildServiceProvider(new InMemoryAwsCloud(), new SystemTextJsonSerializationFactory(options));

        var exception = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IMessagePublisher>());

        await Assert.That(exception.Message).Contains(typeof(OrderPlaced).FullName!);
        await Assert.That(exception.Message).Contains(nameof(SystemTextJsonSerializationFactory));

        // Following the example must keep enums as strings, like the JIT default.
        await Assert.That(exception.Message).Contains("[JsonSourceGenerationOptions(UseStringEnumConverter = true)]");
    }

    [Test]
    public async Task A_Dynamic_Topic_For_A_Type_Missing_From_The_Context_Fails_At_Bus_Build()
    {
        var options = new JsonSerializerOptions(SystemTextJsonMessageBodySerializer.DefaultJsonSerializerOptions)
        {
            TypeInfoResolver = TestMessageOnlySerializerContext.Default,
        };

        var cloud = new InMemoryAwsCloud();
        var services = new ServiceCollection();
        services.AddLogging();
        services.TryAddSingleton<IMessageBodySerializationFactory>(new SystemTextJsonSerializationFactory(options));
        services.AddJustSaying(config =>
        {
            config.Messaging(x => x.WithRegion("eu-west-1"))
                  .Client(x => x.WithClientFactory(() => new InMemoryAwsClientFactory(cloud)));
            config.Publications(x => x.WithTopic<OrderPlaced>(topic => topic.WithTopicName(order => $"orders-{order.Status}")));
        });

        await using var provider = services.BuildServiceProvider();

        var exception = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IMessagePublisher>());

        await Assert.That(exception.Message).Contains(typeof(OrderPlaced).FullName!);
    }

    [Test]
    [Timeout(30_000)]
    public async Task Derived_Message_Published_To_A_Polymorphic_Base_Type_Is_Received_Under_Native_Aot(CancellationToken cancellationToken)
    {
        var cloud = new InMemoryAwsCloud();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<MessageReceivedSignal<WarehouseEvent>>();
        services.TryAddSingleton<IMessageBodySerializationFactory>(CreateSerializationFactory());
        services.AddJustSaying(config =>
        {
            config.Messaging(x => x.WithRegion("eu-west-1"))
                  .Client(x => x.WithClientFactory(() => new InMemoryAwsClientFactory(cloud)));
            config.Publications(x => x.WithTopic<WarehouseEvent>());
            config.Subscriptions(x => x.ForTopic<WarehouseEvent>(sub => sub.WithQueueName("aot-test-warehouse")));
        });
        services.AddJustSayingHandler<WarehouseEvent, SignallingHandler<WarehouseEvent>>();

        await using var provider = services.BuildServiceProvider();

        var (publisher, _) = await StartAsync(provider, cancellationToken);

        await publisher.PublishAsync(new StockReserved("sku-1", 2), cancellationToken);

        var received = await provider.GetRequiredService<MessageReceivedSignal<WarehouseEvent>>().Received.Task.WaitAsync(cancellationToken);

        await Assert.That(received).IsEqualTo(new StockReserved("sku-1", 2));
    }

    [Test]
    [Timeout(30_000)]
    public async Task CloudEvent_Is_Published_And_Received_Under_Native_Aot(CancellationToken cancellationToken)
    {
        var bus = new InMemoryAwsCloud();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<MessageReceivedSignal<OrderPlaced>>();

        // Registered before AddJustSaying so its serialization factory wins the TryAdd there; the
        // source-generated options keep the data payload Native AOT-safe.
        services.AddJustSayingCloudEvents(
            options =>
            {
                options.Source = new Uri("https://orders.example.com/");
                options.DataContentType = "application/vnd.example.order+json";
                options.WithCloudEventType<OrderPlaced>("com.example.orders.placed");
            },
            new JsonSerializerOptions(SystemTextJsonMessageBodySerializer.DefaultJsonSerializerOptions)
            {
                TypeInfoResolver = AotTestSerializerContext.Default,
            });

        services.AddJustSaying(config =>
        {
            config.Messaging(x => x.WithRegion("eu-west-1"))
                  .Client(x => x.WithClientFactory(() => new InMemoryAwsClientFactory(bus)));
            config.Publications(x => x.WithTopic<OrderPlaced>());
            config.Subscriptions(x => x.ForTopic<OrderPlaced>(sub => sub.WithQueueName("aot-test-cloudevents")));
        });
        services.AddJustSayingHandler<OrderPlaced, SignallingHandler<OrderPlaced>>();

        await using var provider = services.BuildServiceProvider();

        // The wire format is a structured-mode CloudEvent, with the message (enums as strings) as its data.
        var json = provider.GetRequiredService<IMessageBodySerializationFactory>()
            .GetSerializer<OrderPlaced>()
            .Serialize(new OrderPlaced("order-ce", OrderStatus.Paid));

        using (var envelope = JsonDocument.Parse(json))
        {
            var root = envelope.RootElement;
            await Assert.That(root.GetProperty("specversion").GetString()).IsEqualTo("1.0");
            await Assert.That(root.GetProperty("type").GetString()).IsEqualTo("com.example.orders.placed");
            await Assert.That(root.GetProperty("source").GetString()).IsEqualTo("https://orders.example.com/");
            await Assert.That(root.GetProperty("data").GetProperty("Status").GetString()).IsEqualTo("Paid");
        }

        await Assert.That(json).Contains("\"datacontenttype\":\"application/vnd.example.order+json\"");

        var (publisher, _) = await StartAsync(provider, cancellationToken);

        await publisher.PublishAsync(new OrderPlaced("order-ce", OrderStatus.Paid), cancellationToken);

        var received = await provider.GetRequiredService<MessageReceivedSignal<OrderPlaced>>().Received.Task.WaitAsync(cancellationToken);

        await Assert.That(received).IsEqualTo(new OrderPlaced("order-ce", OrderStatus.Paid));
    }

    [Test]
    public async Task An_Abstract_Message_Type_Not_Configured_For_Polymorphism_Fails()
    {
        var options = new JsonSerializerOptions(SystemTextJsonMessageBodySerializer.DefaultJsonSerializerOptions)
        {
            TypeInfoResolver = AotTestSerializerContext.Default,
        };

        var exception = Assert.Throws<InvalidOperationException>(() => new SystemTextJsonMessageBodySerializer<PlainWarehouseEvent>(options));

        await Assert.That(exception.Message).Contains("[JsonPolymorphic]");
    }

    [Test]
    public async Task The_Default_Options_Are_Read_Only_Without_Rooting_Reflection()
    {
        var options = SystemTextJsonMessageBodySerializer.DefaultJsonSerializerOptions;

        await Assert.That(options.IsReadOnly).IsTrue();
        Assert.Throws<InvalidOperationException>(() => options.PropertyNameCaseInsensitive = false);
        Assert.Throws<InvalidOperationException>(() => options.TypeInfoResolver = AotTestSerializerContext.Default);

        // Reflection is disabled, so the default options can't provide metadata for any type.
        await Assert.That(options.TryGetTypeInfo(typeof(TestMessage), out _)).IsFalse();
    }

    [Test]
    public async Task A_Copy_Of_The_Default_Options_Can_Be_Customized()
    {
        var options = new JsonSerializerOptions(SystemTextJsonMessageBodySerializer.DefaultJsonSerializerOptions)
        {
            TypeInfoResolver = AotTestSerializerContext.Default,
            WriteIndented = true,
        };

        await Assert.That(options.IsReadOnly).IsFalse();
        await Assert.That(options.PropertyNameCaseInsensitive).IsTrue();

        var serializer = new SystemTextJsonSerializationFactory(options).GetSerializer<TestMessage>();

        await Assert.That(serializer.Serialize(new TestMessage { Content = "indented" })).Contains(Environment.NewLine);
    }

    [Test]
    public async Task A_Generic_Message_Type_Missing_From_The_Context_Is_Named_Readably()
    {
        var options = new JsonSerializerOptions(SystemTextJsonMessageBodySerializer.DefaultJsonSerializerOptions)
        {
            TypeInfoResolver = AotTestSerializerContext.Default,
        };

        var exception = Assert.Throws<InvalidOperationException>(() => new SystemTextJsonMessageBodySerializer<Envelope<OrderPlaced>>(options));

        await Assert.That(exception.Message).Contains("'JustSaying.AotTest.Envelope<JustSaying.AotTest.OrderPlaced>'");
        await Assert.That(exception.Message).Contains("[JsonSerializable(typeof(Envelope<OrderPlaced>))]");
        await Assert.That(exception.Message).DoesNotContain("`1");
    }

    [Test]
    public async Task The_Default_Serializer_Without_A_Context_Fails_At_Bus_Build()
    {
        await using var provider = BuildServiceProvider(new InMemoryAwsCloud(), serializationFactory: null);

        var exception = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IMessagingBus>());

        await Assert.That(exception.Message).Contains("JsonSerializerContext");
    }

    private static SystemTextJsonSerializationFactory CreateSerializationFactory()
    {
        // Copy JustSaying's defaults so the source-generated path reads and writes like the JIT default.
        var options = new JsonSerializerOptions(SystemTextJsonMessageBodySerializer.DefaultJsonSerializerOptions)
        {
            TypeInfoResolver = AotTestSerializerContext.Default,
        };

        return new SystemTextJsonSerializationFactory(options);
    }

    private static ServiceProvider BuildServiceProvider(InMemoryAwsCloud cloud, IMessageBodySerializationFactory serializationFactory)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<MessageReceivedSignal<TestMessage>>();
        services.AddSingleton<MessageReceivedSignal<OrderPlaced>>();

        // The default System.Text.Json factory uses reflection-based options (no source-gen
        // resolver) and can't serialize anything under Native AOT. Register a source-generated
        // factory first so it wins the TryAdd in AddJustSaying.
        if (serializationFactory is not null)
        {
            services.TryAddSingleton(serializationFactory);
        }

        services.AddJustSaying(config =>
        {
            config.Messaging(x => x.WithRegion("eu-west-1"))
                  .Client(x => x.WithClientFactory(() => new InMemoryAwsClientFactory(cloud)));
            config.Publications(x =>
            {
                x.WithTopic<TestMessage>();
                x.WithTopic<OrderPlaced>();
            });
            config.Subscriptions(x =>
            {
                x.ForTopic<TestMessage>(sub => sub.WithQueueName("aot-test-queue"));
                x.ForTopic<OrderPlaced>(sub => sub.WithQueueName("aot-test-orders"));
            });
        });

        services.AddJustSayingHandler<TestMessage, SignallingHandler<TestMessage>>();
        services.AddJustSayingHandler<OrderPlaced, SignallingHandler<OrderPlaced>>();

        return services.BuildServiceProvider();
    }

    private static async Task<(IMessagePublisher Publisher, IMessageBatchPublisher BatchPublisher)> StartAsync(
        ServiceProvider provider,
        CancellationToken cancellationToken)
    {
        var publisher = provider.GetRequiredService<IMessagePublisher>();
        var batchPublisher = provider.GetRequiredService<IMessageBatchPublisher>();
        var listener = provider.GetRequiredService<IMessagingBus>();

        await listener.StartAsync(cancellationToken);
        await publisher.StartAsync(cancellationToken);

        return (publisher, batchPublisher);
    }
}

public sealed class TestMessage : Message
{
    public string Content { get; set; }

    public List<string> Tags { get; } = [];
}

public enum OrderStatus
{
    New,
    Paid,
}

/// <summary>
/// A message that doesn't derive from <see cref="Message"/>.
/// </summary>
public sealed record OrderPlaced(string OrderId, OrderStatus Status);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(StockReserved), "reserved")]
public abstract record WarehouseEvent(string Sku);

public sealed record StockReserved(string Sku, int Quantity) : WarehouseEvent(Sku);

public sealed class Envelope<T>
{
    public T Payload { get; set; }
}

public abstract class PlainWarehouseEvent
{
    public string Sku { get; set; }
}

public sealed class SignallingHandler<T>(MessageReceivedSignal<T> signal) : IHandlerAsync<T>
    where T : class
{
    public Task<bool> Handle(T message)
    {
        signal.Received.TrySetResult(message);
        return Task.FromResult(true);
    }
}

/// <summary>
/// Shared signal used to surface the handled message back to the test without
/// needing to reach into the DI-constructed handler instance.
/// </summary>
public sealed class MessageReceivedSignal<T>
{
    public TaskCompletionSource<T> Received { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>
/// Adapts the in-memory InMemoryAws cloud to JustSaying's <see cref="IAwsClientFactory"/>
/// so the whole round trip stays in-process.
/// </summary>
public sealed class InMemoryAwsClientFactory(InMemoryAwsCloud cloud) : IAwsClientFactory
{
    public IAmazonSimpleNotificationService GetSnsClient(RegionEndpoint region) => cloud.CreateSnsClient(region?.SystemName);

    public IAmazonSQS GetSqsClient(RegionEndpoint region) => cloud.CreateSqsClient(region?.SystemName);
}

// JustSaying's JIT default writes enums as strings, but its JsonStringEnumConverter needs dynamic
// code, so it isn't added under Native AOT. Without UseStringEnumConverter a source-generated
// context writes enums as numbers, and can't read the strings that JIT (and v8 Newtonsoft)
// services send.
[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(TestMessage))]
[JsonSerializable(typeof(OrderPlaced))]
[JsonSerializable(typeof(WarehouseEvent))]
[JsonSerializable(typeof(PlainWarehouseEvent))]
public sealed partial class AotTestSerializerContext : JsonSerializerContext;

[JsonSerializable(typeof(TestMessage))]
public sealed partial class TestMessageOnlySerializerContext : JsonSerializerContext;
