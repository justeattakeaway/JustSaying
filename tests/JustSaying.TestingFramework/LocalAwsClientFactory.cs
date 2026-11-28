using Amazon;
using Amazon.SimpleNotificationService;
using Amazon.SQS;
using InMemoryAws;
using JustSaying.AwsTools;

namespace JustSaying.TestingFramework;

public sealed class LocalAwsClientFactory : IAwsClientFactory
{
    private readonly InMemoryAwsCloud _cloud;

    public LocalAwsClientFactory(InMemoryAwsCloud cloud)
    {
        _cloud = cloud;
    }

    public IAmazonSimpleNotificationService GetSnsClient(RegionEndpoint region)
    {
        return _cloud.CreateSnsClient(region?.SystemName);
    }

    public IAmazonSQS GetSqsClient(RegionEndpoint region)
    {
        return _cloud.CreateSqsClient(region?.SystemName);
    }
}
