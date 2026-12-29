using JustSaying.Fluent;

namespace JustSaying.UnitTests.Fluent;

public class WhenConfiguringAMaximumMessageSize
{
    [Test]
    [Arguments(-1)]
    [Arguments(1023)]
    [Arguments(1024 * 1024 + 1)]
    public void ASizeOutsideTheSupportedRangeIsRejected(int maximumMessageSize)
    {
        Should.Throw<ArgumentOutOfRangeException>(() => TopicDestination.Named("orders", t => t.WithMaximumMessageSize(maximumMessageSize)))
            .ParamName.ShouldBe("maximumMessageSize");
        Should.Throw<ArgumentOutOfRangeException>(() => new TopicPublicationBuilder<object>().WithMaximumMessageSize(maximumMessageSize))
            .ParamName.ShouldBe("maximumMessageSize");
        Should.Throw<ArgumentOutOfRangeException>(() => new QueuePublicationBuilder<object>().WithMaximumMessageSize(maximumMessageSize))
            .ParamName.ShouldBe("maximumMessageSize");
    }

    [Test]
    [Arguments(1024)]
    [Arguments(1024 * 1024)]
    public void ASizeAtTheBoundariesIsAccepted(int maximumMessageSize)
    {
        TopicDestination.Named("orders", t => t.WithMaximumMessageSize(maximumMessageSize))
            .Infrastructure.MaximumMessageSize.ShouldBe(maximumMessageSize);
        Should.NotThrow(() => new TopicPublicationBuilder<object>().WithMaximumMessageSize(maximumMessageSize));
        Should.NotThrow(() => new QueuePublicationBuilder<object>().WithMaximumMessageSize(maximumMessageSize));
    }
}
