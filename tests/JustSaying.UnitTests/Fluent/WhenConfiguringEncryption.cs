using JustSaying.AwsTools.QueueCreation;
using JustSaying.Fluent;

namespace JustSaying.UnitTests.Fluent;

/// <summary>
/// A KMS master key id is required wherever encryption is configured — whether as a key id or as a
/// <see cref="ServerSideEncryption"/> — so a blank one fails at registration rather than as an AWS
/// error (or silently unencrypted) on startup.
/// </summary>
public class WhenConfiguringEncryption
{
    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("   ")]
    public void A_Queue_Encryption_Without_A_Key_Is_Rejected(string kmsMasterKeyId)
    {
        var exception = Should.Throw<ArgumentException>(() => QueueDestination.Named(
            "orders",
            q => q.WithEncryption(new ServerSideEncryption { KmsMasterKeyId = kmsMasterKeyId })));

        exception.ParamName.ShouldBe("encryption");
        exception.Message.ShouldContain("KmsMasterKeyId");
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("   ")]
    public void A_Topic_Encryption_Without_A_Key_Is_Rejected(string kmsMasterKeyId)
    {
        var exception = Should.Throw<ArgumentException>(() => TopicDestination.Named(
            "orders",
            t => t.WithEncryption(new ServerSideEncryption { KmsMasterKeyId = kmsMasterKeyId })));

        exception.ParamName.ShouldBe("encryption");
        exception.Message.ShouldContain("KmsMasterKeyId");
    }

    [Test]
    public void A_Null_Encryption_Is_Rejected()
    {
        Should.Throw<ArgumentNullException>(() => QueueDestination.Named("orders", q => q.WithEncryption((ServerSideEncryption)null)))
            .ParamName.ShouldBe("encryption");
        Should.Throw<ArgumentNullException>(() => TopicDestination.Named("orders", t => t.WithEncryption((ServerSideEncryption)null)))
            .ParamName.ShouldBe("encryption");
    }

    [Test]
    public void An_Encryption_With_A_Key_Is_Accepted()
    {
        var encryption = new ServerSideEncryption { KmsMasterKeyId = "alias/orders" };

        QueueDestination.Named("orders", q => q.WithEncryption(encryption)).Infrastructure.Encryption.ShouldBeSameAs(encryption);
        TopicDestination.Named("orders", t => t.WithEncryption(encryption)).Infrastructure.Encryption.ShouldBeSameAs(encryption);
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("   ")]
    public void A_Queue_Configuration_With_Encryption_But_No_Key_Is_Invalid(string kmsMasterKeyId)
    {
        var configuration = new SqsBasicConfiguration
        {
            QueueName = "orders",
            ServerSideEncryption = new ServerSideEncryption { KmsMasterKeyId = kmsMasterKeyId },
        };

        Should.Throw<ConfigurationErrorsException>(configuration.Validate).Message.ShouldContain("KmsMasterKeyId");
    }

    [Test]
    public void A_Queue_Configuration_With_An_Encryption_Key_Is_Valid()
    {
        var configuration = new SqsBasicConfiguration
        {
            QueueName = "orders",
            ServerSideEncryption = new ServerSideEncryption { KmsMasterKeyId = "alias/orders" },
        };

        configuration.Validate();
    }
}
