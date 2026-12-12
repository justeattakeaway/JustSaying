using System.Text.Json;
using JustSaying.Messaging.MessageSerialization;
using Microsoft.Extensions.DependencyInjection;

namespace JustSaying.CloudEvents.Tests;

/// <summary>
/// With <see cref="CloudEventOptions.UseAsDefault"/>, the app's own serialization factory is replaced
/// by CloudEvents, so the one it replaced is captured and built for the <c>data</c> payload — however
/// it was registered: as an instance, a factory, or an implementation type (built with its
/// constructor's dependencies from the container, which the trimming annotations on
/// <see cref="ServiceDescriptor.ImplementationType"/> keep for Native AOT).
/// </summary>
public class WhenResolvingTheAppSerializationFactory
{
    private sealed class OrderPlaced
    {
        public string OrderId { get; set; }
    }

    public sealed class NamingPolicyHolder
    {
        public JsonSerializerOptions Options { get; } = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    }

    // Registered by type, with a constructor dependency the container must supply.
    public sealed class AppSerializationFactory(NamingPolicyHolder holder) : IMessageBodySerializationFactory
    {
        private readonly SystemTextJsonSerializationFactory _inner = new(holder.Options);

        public IMessageBodySerializer<T> GetSerializer<T>() where T : class => _inner.GetSerializer<T>();
    }

    private static async Task<string> SerializeDataAsync(Action<IServiceCollection> registerAppFactory, bool cloudEventsFirst)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IMessagingConfig>(new MessagingConfig());
        services.AddSingleton<NamingPolicyHolder>();

        void AddCloudEvents() => services.AddJustSayingCloudEvents(options =>
        {
            options.Source = new Uri("/orders", UriKind.Relative);
            options.MapType<OrderPlaced>("com.example.orders.order.placed");
            options.UseAsDefault = true;
        });

        if (cloudEventsFirst)
        {
            AddCloudEvents();
            registerAppFactory(services);
        }
        else
        {
            registerAppFactory(services);
            AddCloudEvents();
        }

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        var json = provider.GetRequiredService<IMessageBodySerializationFactory>()
            .GetSerializer<OrderPlaced>()
            .Serialize(new OrderPlaced { OrderId = "1" });

        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("data").GetRawText();
    }

    [Test]
    public async Task An_App_Factory_Registered_By_Type_Is_Built_With_Its_Dependencies()
    {
        var data = await SerializeDataAsync(s => s.AddSingleton<IMessageBodySerializationFactory, AppSerializationFactory>(), cloudEventsFirst: false);

        await Assert.That(data).IsEqualTo("""{"order_id":"1"}""");
    }

    [Test]
    public async Task An_App_Factory_Registered_By_Factory_Is_Used()
    {
        var data = await SerializeDataAsync(
            s => s.AddSingleton<IMessageBodySerializationFactory>(sp => new AppSerializationFactory(sp.GetRequiredService<NamingPolicyHolder>())),
            cloudEventsFirst: false);

        await Assert.That(data).IsEqualTo("""{"order_id":"1"}""");
    }

    [Test]
    public async Task An_App_Factory_Registered_After_UseAsDefault_Replaces_CloudEvents_As_The_App_Default()
    {
        // A registration added after AddJustSayingCloudEvents is the app's own choice of default (as
        // with any later AddSingleton); the CloudEvents factory keeps System.Text.Json for its data.
        var services = new ServiceCollection();
        services.AddSingleton<IMessagingConfig>(new MessagingConfig());
        services.AddSingleton<NamingPolicyHolder>();
        services.AddJustSayingCloudEvents(options => options.UseAsDefault = true);
        services.AddSingleton<IMessageBodySerializationFactory, AppSerializationFactory>();

        await using var provider = services.BuildServiceProvider();

        await Assert.That(provider.GetRequiredService<IMessageBodySerializationFactory>()).IsTypeOf<AppSerializationFactory>();
    }
}
