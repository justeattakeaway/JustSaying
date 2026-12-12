using JustSaying.Messaging;
using JustSaying.Messaging.Interrogation;
using JustSaying.TestingFramework;
using NSubstitute;

namespace JustSaying.UnitTests.JustSayingBus
{
    /// <summary>
    /// Published message types are listed by their readable name. Closed generics of one generic type
    /// share a CLR <see cref="Type.Name"/> (<c>Envelope`1</c>), and so do same-named types in different
    /// namespaces, so neither may make interrogating the bus throw.
    /// </summary>
    public class WhenInterrogatingPublishersWithCollidingTypeNames : GivenAServiceBus
    {
        public sealed class OrderPlaced;

        public sealed class OrderShipped;

        public sealed class Envelope<T>;

        protected override Task WhenAsync() => Task.CompletedTask;

        [Test]
        public void ClosedGenericsOfOneTypeAreListedByTheirReadableNames()
        {
            AddPublisher<Envelope<OrderPlaced>>();
            AddPublisher<Envelope<OrderShipped>>();

            var publishedTypes = PublishedMessageTypes();

            publishedTypes.Keys.ShouldBe(["Envelope<OrderPlaced>", "Envelope<OrderShipped>"], ignoreOrder: true);
        }

        [Test]
        public void SameNamedTypesInDifferentNamespacesAreListedByTheirFullNames()
        {
            AddPublisher<Sales.Order>();
            AddPublisher<Shipping.Order>();
            AddPublisher<SimpleMessage>();

            var publishedTypes = PublishedMessageTypes();

            publishedTypes.Keys.ShouldBe(
                [typeof(Sales.Order).FullName, typeof(Shipping.Order).FullName, nameof(SimpleMessage)],
                ignoreOrder: true);
        }

        [Test]
        public void ClosedGenericsOfSameNamedTypesAreListedByTheirReadableFullNames()
        {
            AddPublisher<Envelope<Sales.Order>>();
            AddPublisher<Envelope<Shipping.Order>>();

            var publishedTypes = PublishedMessageTypes();

            publishedTypes.Keys.ShouldBe(
                [
                    $"{typeof(WhenInterrogatingPublishersWithCollidingTypeNames).FullName}+Envelope<{typeof(Sales.Order).FullName}>",
                    $"{typeof(WhenInterrogatingPublishersWithCollidingTypeNames).FullName}+Envelope<{typeof(Shipping.Order).FullName}>",
                ],
                ignoreOrder: true);
        }

        private Dictionary<string, InterrogationResult> PublishedMessageTypes()
        {
            dynamic response = SystemUnderTest.Interrogate();
            return response.Data.PublishedMessageTypes;
        }

        private void AddPublisher<T>() where T : class
            => SystemUnderTest.AddMessagePublisher<T>(Substitute.For<IMessagePublisher>());
    }
}

namespace JustSaying.UnitTests.JustSayingBus.Sales
{
    public sealed class Order;
}

namespace JustSaying.UnitTests.JustSayingBus.Shipping
{
    public sealed class Order;
}
