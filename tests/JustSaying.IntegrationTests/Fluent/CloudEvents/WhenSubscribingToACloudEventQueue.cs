using JustSaying.CloudEvents;
using JustSaying.Fluent;
using JustSaying.Messaging.MessageHandling;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace JustSaying.IntegrationTests.Fluent.CloudEvents;

/// <summary>
/// <c>ForCloudEventQueue&lt;T&gt;</c>/<c>ForCloudEventQueueData&lt;T&gt;</c> are the point-to-point
/// subscriptions matching <c>WithCloudEventQueue&lt;T&gt;</c>. With no <c>type</c> given, both ends use
/// the type mapped with <see cref="CloudEventOptions.MapType{TMessage}"/>.
/// </summary>
public class WhenSubscribingToACloudEventQueue : IntegrationTestBase
{
    private const string ParcelShippedType = "com.example.parcels.parcel.shipped";

    public sealed class QueuedParcelShipped
    {
        public string ParcelId { get; set; }
    }

    [Test]
    public async Task Then_The_Envelope_Round_Trips_Through_The_Queue_Named_After_The_Payload_Type()
    {
        // Arrange - neither registration states the type or the queue: both come from T.
        var completionSource = new TaskCompletionSource<CloudEvent<QueuedParcelShipped>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = Substitute.For<IHandlerAsync<CloudEvent<QueuedParcelShipped>>>();
        handler.Handle(Arg.Any<CloudEvent<QueuedParcelShipped>>())
            .Returns(true)
            .AndDoes(call => completionSource.TrySetResult(call.Arg<CloudEvent<QueuedParcelShipped>>()));

        var services = GivenJustSaying()
            .ConfigureJustSaying(builder => builder
                .Publications(p => p.WithCloudEventQueue<QueuedParcelShipped>())
                .Subscriptions(s => s.ForCloudEventQueue<QueuedParcelShipped>()))
            .AddSingleton(handler);

        services.AddJustSayingCloudEvents(options =>
        {
            options.Source = new Uri("/parcels", UriKind.Relative);
            options.MapType<QueuedParcelShipped>(ParcelShippedType);
        });

        await WhenAsync(
            services,
            async (publisher, listener, cancellationToken) =>
            {
                await listener.StartAsync(cancellationToken);
                await publisher.StartAsync(cancellationToken);

                // Act
                await publisher.PublishAsync(new QueuedParcelShipped { ParcelId = "parcel-1" }, cancellationToken);

                // Assert
                var received = await completionSource.Task.WaitAsync(cancellationToken);
                received.Type.ShouldBe(ParcelShippedType);
                received.Source.OriginalString.ShouldBe("/parcels");
                received.Data.ParcelId.ShouldBe("parcel-1");

                var sqs = CreateClientFactory().GetSqsClient(Region);
                (await sqs.GetQueueUrlAsync("queuedparcelshipped", cancellationToken)).QueueUrl.ShouldNotBeNullOrEmpty();
            });
    }

    [Test]
    public async Task Then_The_Data_Subscription_Hands_The_Handler_The_Bare_Payload()
    {
        // Arrange
        var completionSource = new TaskCompletionSource<QueuedParcelShipped>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = Substitute.For<IHandlerAsync<QueuedParcelShipped>>();
        handler.Handle(Arg.Any<QueuedParcelShipped>())
            .Returns(true)
            .AndDoes(call => completionSource.TrySetResult(call.Arg<QueuedParcelShipped>()));

        var destination = QueueDestination.Named(UniqueName);
        var services = GivenJustSaying()
            .ConfigureJustSaying(builder => builder
                .Publications(p => p.WithCloudEventQueue<QueuedParcelShipped>(destination, ParcelShippedType, new Uri("/parcels", UriKind.Relative)))
                .Subscriptions(s => s.ForCloudEventQueueData<QueuedParcelShipped>(destination, ParcelShippedType)))
            .AddSingleton(handler);

        services.AddJustSayingCloudEvents();

        await WhenAsync(
            services,
            async (publisher, listener, cancellationToken) =>
            {
                await listener.StartAsync(cancellationToken);
                await publisher.StartAsync(cancellationToken);

                // Act - the envelope shape is accepted by the same publication.
                await publisher.PublishAsync(new CloudEvent<QueuedParcelShipped>(new QueuedParcelShipped { ParcelId = "parcel-2" }), cancellationToken);

                // Assert
                (await completionSource.Task.WaitAsync(cancellationToken)).ParcelId.ShouldBe("parcel-2");
            });
    }

    [Test]
    public void Then_A_Subscription_Without_A_Type_Or_Mapping_Fails_When_The_Bus_Is_Built()
    {
        // Arrange
        var services = GivenJustSaying()
            .ConfigureJustSaying(builder => builder
                .Subscriptions(s => s.ForCloudEventQueueData<QueuedParcelShipped>(QueueDestination.Named(UniqueName))))
            .AddSingleton(Substitute.For<IHandlerAsync<QueuedParcelShipped>>());

        services.AddJustSayingCloudEvents();

        var serviceProvider = services.BuildServiceProvider();

        // Act
        var exception = Should.Throw<InvalidOperationException>(() => serviceProvider.GetRequiredService<IMessagingBus>());

        // Assert - the error names the registration to fix and the mapping alternative.
        exception.Message.ShouldContain("ForCloudEventQueueData<QueuedParcelShipped>");
        exception.Message.ShouldContain("MapType<QueuedParcelShipped>");
    }
}
