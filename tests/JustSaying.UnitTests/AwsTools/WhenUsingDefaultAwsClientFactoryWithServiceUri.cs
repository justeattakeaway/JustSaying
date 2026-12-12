using Amazon;
using Amazon.Runtime;
using Amazon.SimpleNotificationService;
using Amazon.SQS;
using JustSaying.AwsTools;

namespace JustSaying.UnitTests.AwsTools;

public class WhenUsingDefaultAwsClientFactoryWithServiceUri
{
    private static readonly Uri ServiceUri = new("http://localhost:4566");
    private static readonly AWSCredentials Credentials = new BasicAWSCredentials("accessKey", "secretKey");

    [Test]
    public void SnsClientPreservesRegionForSigning()
    {
        var factory = new DefaultAwsClientFactory(Credentials) { ServiceUri = ServiceUri };

        using var client = (AmazonSimpleNotificationServiceClient)factory.GetSnsClient(RegionEndpoint.EUWest1);

        client.Config.ServiceURL.ShouldBe(ServiceUri.ToString());
        client.Config.AuthenticationRegion.ShouldBe("eu-west-1");
    }

    [Test]
    public void SqsClientPreservesRegionForSigning()
    {
        var factory = new DefaultAwsClientFactory(Credentials) { ServiceUri = ServiceUri };

        using var client = (AmazonSQSClient)factory.GetSqsClient(RegionEndpoint.EUWest1);

        client.Config.ServiceURL.ShouldBe(ServiceUri.ToString());
        client.Config.AuthenticationRegion.ShouldBe("eu-west-1");
    }

    [Test]
    public void SnsClientWithoutServiceUriUsesRegionEndpoint()
    {
        var factory = new DefaultAwsClientFactory(Credentials);

        using var client = (AmazonSimpleNotificationServiceClient)factory.GetSnsClient(RegionEndpoint.EUWest1);

        client.Config.RegionEndpoint.ShouldBe(RegionEndpoint.EUWest1);
        client.Config.AuthenticationRegion.ShouldBeNull();
    }

    [Test]
    public void SqsClientWithoutServiceUriUsesRegionEndpoint()
    {
        var factory = new DefaultAwsClientFactory(Credentials);

        using var client = (AmazonSQSClient)factory.GetSqsClient(RegionEndpoint.EUWest1);

        client.Config.RegionEndpoint.ShouldBe(RegionEndpoint.EUWest1);
        client.Config.AuthenticationRegion.ShouldBeNull();
    }

    [Test]
    public void SnsConfigureOverrideCanChangeAuthenticationRegion()
    {
        var factory = new OverridingClientFactory(Credentials) { ServiceUri = ServiceUri };

        using var client = (AmazonSimpleNotificationServiceClient)factory.GetSnsClient(RegionEndpoint.EUWest1);

        client.Config.AuthenticationRegion.ShouldBe(OverridingClientFactory.OverrideRegion);
    }

    [Test]
    public void SqsConfigureOverrideCanChangeAuthenticationRegion()
    {
        var factory = new OverridingClientFactory(Credentials) { ServiceUri = ServiceUri };

        using var client = (AmazonSQSClient)factory.GetSqsClient(RegionEndpoint.EUWest1);

        client.Config.AuthenticationRegion.ShouldBe(OverridingClientFactory.OverrideRegion);
    }

    private sealed class OverridingClientFactory(AWSCredentials credentials) : DefaultAwsClientFactory(credentials)
    {
        public const string OverrideRegion = "ap-southeast-2";

        protected override void Configure(AmazonSimpleNotificationServiceConfig config)
            => config.AuthenticationRegion = OverrideRegion;

        protected override void Configure(AmazonSQSConfig config)
            => config.AuthenticationRegion = OverrideRegion;
    }
}
