using Amazon;
using Amazon.SQS;
using JustSaying.AwsTools;
using JustSaying.Fluent;
using JustSaying.Messaging.Channels.Receive;
using JustSaying.Messaging.MessageSerialization;
using JustSaying.Messaging.Monitoring;
using JustSaying.TestingFramework;
using JustSaying.UnitTests.Messaging.Channels.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace JustSaying.UnitTests.Fluent;

/// <summary>
/// <c>WithQueueUrl&lt;T&gt;</c>/<c>WithQueueUri&lt;T&gt;</c> take a region, as
/// <c>ForQueueUrl&lt;T&gt;</c>/<c>ForQueueUri&lt;T&gt;</c> do, for a queue URL that doesn't say its region
/// (such as a local emulator's); the publisher's SQS client is created for that region.
/// </summary>
public class WhenPublishingToAQueueByUrl
{
    private const string LocalQueueUrl = "http://localhost:4566/000000000000/orders";

    private static RegionEndpoint ConfigureAndCaptureRegion(Action<PublicationsBuilder> configure)
    {
        var clientFactory = Substitute.For<IAwsClientFactory>();
        clientFactory.GetSqsClient(Arg.Any<RegionEndpoint>()).Returns(Substitute.For<IAmazonSQS>());
        var proxy = Substitute.For<IAwsClientFactoryProxy>();
        proxy.GetAwsClientFactory().Returns(clientFactory);

        using var bus = new JustSaying.JustSayingBus(
            new MessagingConfig { Region = "eu-west-1" },
            new SystemTextJsonSerializationFactory(SystemTextJsonMessageBodySerializer.DefaultJsonSerializerOptions),
            new MessageReceivePauseSignal(),
            NullLoggerFactory.Instance,
            Substitute.For<IMessageMonitor>());

        var publications = new PublicationsBuilder(new MessagingBusBuilder());
        configure(publications);
        publications.Configure(bus, proxy, NullLoggerFactory.Instance, new InMemoryServiceResolver());

        return (RegionEndpoint)clientFactory.ReceivedCalls().Single().GetArguments()[0];
    }

    [Test]
    public void The_Region_Of_A_Queue_Url_Can_Be_Stated()
    {
        ConfigureAndCaptureRegion(p => p.WithQueueUrl<Order>(LocalQueueUrl, "us-west-2")).ShouldBe(RegionEndpoint.USWest2);
        ConfigureAndCaptureRegion(p => p.WithQueueUri<Order>(new Uri(LocalQueueUrl), "us-west-2")).ShouldBe(RegionEndpoint.USWest2);
    }

    [Test]
    public void The_Region_And_A_Configure_Callback_Can_Both_Be_Given()
    {
        var configured = false;

        ConfigureAndCaptureRegion(p => p.WithQueueUrl<Order>(LocalQueueUrl, "us-west-2", q => configured = q is not null)).ShouldBe(RegionEndpoint.USWest2);
        configured.ShouldBeTrue();
    }

    [Test]
    public void The_Region_Is_Inferred_From_An_Aws_Queue_Url()
    {
        ConfigureAndCaptureRegion(p => p.WithQueueUrl<Order>("https://sqs.ap-southeast-2.amazonaws.com/111122223333/orders"))
            .ShouldBe(RegionEndpoint.APSoutheast2);
        ConfigureAndCaptureRegion(p => p.WithQueueUrl<Order>("https://sqs.ap-southeast-2.amazonaws.com/111122223333/orders", regionName: null, configure: null))
            .ShouldBe(RegionEndpoint.APSoutheast2);
    }

    [Test]
    public void A_Configure_Callback_Alone_Still_Binds_Positionally()
    {
        // A null second argument binds to the configure overload, as before the region overload was added.
        ConfigureAndCaptureRegion(p => p.WithQueueUrl<Order>("https://sqs.eu-central-1.amazonaws.com/111122223333/orders", null))
            .ShouldBe(RegionEndpoint.EUCentral1);
        ConfigureAndCaptureRegion(p => p.WithQueueUri<Order>(new Uri("https://sqs.eu-central-1.amazonaws.com/111122223333/orders"), q => { }))
            .ShouldBe(RegionEndpoint.EUCentral1);
    }

    [Test]
    public void A_Region_That_Contradicts_The_Url_Is_Rejected()
    {
        var publications = new PublicationsBuilder(new MessagingBusBuilder());

        Should.Throw<ArgumentException>(() => publications.WithQueueUrl<Order>("https://sqs.eu-west-1.amazonaws.com/111122223333/orders", "us-east-1"))
            .ParamName.ShouldBe("regionName");
        Should.Throw<ArgumentException>(() => publications.WithQueueUri<Order>(new Uri("https://sqs.eu-west-1.amazonaws.com/111122223333/orders"), "us-east-1"))
            .ParamName.ShouldBe("regionName");
    }

    [Test]
    public void A_Null_Url_Is_Rejected()
    {
        var publications = new PublicationsBuilder(new MessagingBusBuilder());

        Should.Throw<ArgumentNullException>(() => publications.WithQueueUrl<Order>(null, "us-east-1")).ParamName.ShouldBe("queueUrl");
        Should.Throw<ArgumentNullException>(() => publications.WithQueueUri<Order>(null, "us-east-1")).ParamName.ShouldBe("queueUrl");
    }
}
