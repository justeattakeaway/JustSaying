using JustSaying.AwsTools.MessageHandling;
using JustSaying.Fluent;
using JustSaying.Messaging.Compression;

namespace JustSaying.UnitTests.Fluent;

public class WhenResolvingPublicationCompression
{
    private sealed class Envelope<T>;

    private sealed class Order;

    [Test]
    public void Compressing_A_Self_Describing_Publication_Names_The_Type_Readably()
    {
        var exception = Should.Throw<InvalidOperationException>(() => PublicationCompression.Resolve<Envelope<Order>>(
            new PublishCompressionOptions { CompressionEncoding = ContentEncodings.GzipBase64 },
            busDefault: null,
            isSelfDescribing: true));

        exception.Message.ShouldContain("'Envelope<Order>'");
        exception.Message.ShouldNotContain("`1");
    }

    [Test]
    public void A_Self_Describing_Publication_Never_Takes_The_Bus_Default()
    {
        PublicationCompression.Resolve<Order>(
                configured: null,
                busDefault: new PublishCompressionOptions { CompressionEncoding = ContentEncodings.GzipBase64 },
                isSelfDescribing: true)
            .ShouldBeNull();
    }
}
