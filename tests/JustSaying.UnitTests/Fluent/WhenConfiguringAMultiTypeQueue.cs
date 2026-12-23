using JustSaying.AwsTools;
using JustSaying.AwsTools.MessageHandling;
using JustSaying.AwsTools.QueueCreation;
using JustSaying.Fluent;
using JustSaying.Messaging.Channels.Receive;
using JustSaying.Messaging.Channels.SubscriptionGroups;
using JustSaying.Messaging.MessageHandling;
using JustSaying.Messaging.MessageSerialization;
using JustSaying.Messaging.Middleware;
using JustSaying.Messaging.Middleware.Logging;
using JustSaying.Messaging.Middleware.PostProcessing;
using JustSaying.Messaging.Monitoring;
using JustSaying.TestingFramework;
using JustSaying.UnitTests.Messaging.Channels.Fakes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace JustSaying.UnitTests.Fluent;

/// <summary>
/// Configures a multi-type queue subscription against a bus with a substituted queue creator, to check
/// what it registers: one handler pipeline per message type however often the type is registered, the
/// queue created once however many topics it is subscribed to, and cross-account topic subscriptions.
/// </summary>
public class WhenConfiguringAMultiTypeQueue
{
    private readonly IMessageMonitor _monitor = Substitute.For<IMessageMonitor>();

    private JustSaying.JustSayingBus Bus { get; }

    private InMemoryServiceResolver Resolver { get; }

    public WhenConfiguringAMultiTypeQueue()
    {
        Bus = new JustSaying.JustSayingBus(
            new MessagingConfig { Region = "eu-west-1" },
            new SystemTextJsonSerializationFactory(SystemTextJsonMessageBodySerializer.DefaultJsonSerializerOptions),
            new MessageReceivePauseSignal(),
            NullLoggerFactory.Instance,
            _monitor);

        Resolver = new InMemoryServiceResolver(
            TextWriter.Null,
            _monitor,
            services => services
                // Each type's pipeline needs its own instances of the default middlewares.
                .AddTransient<LoggingMiddleware>()
                .AddTransient<SqsPostProcessorMiddleware>()
                .AddSingleton(Substitute.For<IHandlerAsync<Order>>())
                .AddSingleton(Substitute.For<IHandlerAsync<SimpleMessage>>()));
    }

    [After(Test)]
    public void DisposeBus() => Bus.Dispose();

    private static IVerifyAmazonQueues CreateCreator(bool canSubscribeAnExistingQueue = true)
    {
        var creator = canSubscribeAnExistingQueue
            ? Substitute.For<IVerifyAmazonQueues, ISubscribeQueuesToTopics>()
            : Substitute.For<IVerifyAmazonQueues>();

        creator.EnsureQueueExists(Arg.Any<string>(), Arg.Any<SqsReadConfiguration>())
            .Returns(_ => new QueueWithAsyncStartup(Substitute.For<ISqsQueue>()));
        creator.EnsureTopicExistsWithQueueSubscribed(Arg.Any<string>(), Arg.Any<SqsReadConfiguration>())
            .Returns(_ => new QueueWithAsyncStartup(Substitute.For<ISqsQueue>()));

        if (creator is ISubscribeQueuesToTopics subscriber)
        {
            subscriber.SubscribeQueueToTopic(Arg.Any<string>(), Arg.Any<SqsReadConfiguration>(), Arg.Any<ISqsQueue>())
                .Returns(_ => _ => Task.CompletedTask);
        }

        return creator;
    }

    private void Configure(Action<MultiTypeQueueSubscriptionBuilder> configure, IVerifyAmazonQueues creator = null)
    {
        var builder = new MultiTypeQueueSubscriptionBuilder(QueueDestination.Named("orders"));
        configure(builder);

        ((ISubscriptionBuilder<object>)builder).Configure(
            Bus,
            Resolver,
            Resolver,
            creator ?? CreateCreator(),
            Substitute.For<IAwsClientFactoryProxy>(),
            NullLoggerFactory.Instance);
    }

    private static Action<HandlerMiddlewareBuilder> CountingMiddleware(Action onBuild)
        => builder =>
        {
            onBuild();
            builder.Use(new MarkerMiddleware()).UseDefaults<Order>(typeof(IHandlerAsync<Order>));
        };

    // Whether the pipeline registered for Order is the custom one (rather than the default pipeline of
    // another registration of the type, which would have replaced it).
    private bool OrderPipelineIsCustom()
        => Bus.MiddlewareMap.Get("orders", typeof(Order)).Interrogate().Any(name => name.EndsWith(nameof(MarkerMiddleware), StringComparison.Ordinal));

    private sealed class MarkerMiddleware : MiddlewareBase<HandleMessageContext, bool>
    {
        protected override Task<bool> RunInnerAsync(HandleMessageContext context, Func<CancellationToken, Task<bool>> func, CancellationToken stoppingToken)
            => func(stoppingToken);
    }

    [Test]
    public void A_Type_Registered_Twice_With_Default_Middleware_Gets_One_Pipeline()
    {
        // Act - the migration shape: one type read by two discriminator values.
        Configure(q => q
            .Handling<Order>()
            .Handling<Order>("com.example.order"));

        // Assert
        Bus.MiddlewareMap.Contains("orders", typeof(Order)).ShouldBeTrue();
        Bus.MiddlewareMap.Types.Count(type => type == typeof(Order)).ShouldBe(1);
        OrderPipelineIsCustom().ShouldBeFalse();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public void A_Custom_Middleware_On_Either_Registration_Of_A_Type_Is_Kept(bool customFirst)
    {
        // Arrange
        var builds = 0;
        var custom = CountingMiddleware(() => builds++);

        // Act - whichever registration carries the configuration, the other doesn't overwrite it.
        Configure(q =>
        {
            if (customFirst)
            {
                q.Handling<Order>(middlewareConfiguration: custom).Handling<Order>("com.example.order");
            }
            else
            {
                q.Handling<Order>().Handling<Order>("com.example.order", custom);
            }
        });

        // Assert
        builds.ShouldBe(1);
        OrderPipelineIsCustom().ShouldBeTrue();
    }

    [Test]
    public void The_Same_Middleware_Configuration_On_Both_Registrations_Is_Applied_Once()
    {
        // Arrange
        var builds = 0;
        var custom = CountingMiddleware(() => builds++);

        // Act
        Configure(q => q
            .Handling<Order>(middlewareConfiguration: custom)
            .Handling<Order>("com.example.order", custom));

        // Assert
        builds.ShouldBe(1);
        OrderPipelineIsCustom().ShouldBeTrue();
    }

    [Test]
    public void Different_Middleware_Configurations_For_One_Type_Fail()
    {
        // Arrange
        var first = CountingMiddleware(() => { });
        var second = CountingMiddleware(() => { });

        // Act
        var exception = Should.Throw<InvalidOperationException>(() => Configure(q => q
            .Handling<Order>(middlewareConfiguration: first)
            .Handling<Order>("com.example.order", second)));

        // Assert
        exception.Message.ShouldContain("'JustSaying.TestingFramework.Order'");
        exception.Message.ShouldContain("'orders'");
        exception.Message.ShouldContain(".Handling<Order>()");
        exception.Message.ShouldContain(".Handling<Order>(\"com.example.order\")");
        exception.Message.ShouldContain("one handler pipeline per message type");
    }

    [Test]
    public void Different_Types_Keep_Their_Own_Middleware()
    {
        // Arrange
        var orderBuilds = 0;
        var messageBuilds = 0;

        // Act
        Configure(q => q
            .Handling<Order>(middlewareConfiguration: CountingMiddleware(() => orderBuilds++))
            .Handling<SimpleMessage>(middlewareConfiguration: b =>
            {
                messageBuilds++;
                b.UseDefaults<SimpleMessage>(typeof(IHandlerAsync<SimpleMessage>));
            }));

        // Assert
        orderBuilds.ShouldBe(1);
        messageBuilds.ShouldBe(1);
    }

    [Test]
    public void A_Queue_Subscribed_To_Several_Topics_Is_Ensured_Once()
    {
        // Arrange
        var creator = CreateCreator();

        // Act
        Configure(
            q => q
                .Handling<Order>()
                .Handling<SimpleMessage>()
                .SubscribeToTopic<Order>()
                .SubscribeToTopic<SimpleMessage>()
                .SubscribeToTopic(TopicDestination.Named("audit")),
            creator);

        // Assert - the queue is created, and its attributes and tags converged, once; then each topic is subscribed.
        creator.Received(1).EnsureQueueExists("eu-west-1", Arg.Is<SqsReadConfiguration>(c => c.QueueName == "orders"));
        creator.DidNotReceiveWithAnyArgs().EnsureTopicExistsWithQueueSubscribed(default, default);

        var subscriber = (ISubscribeQueuesToTopics)creator;
        subscriber.Received(3).SubscribeQueueToTopic("eu-west-1", Arg.Any<SqsReadConfiguration>(), Arg.Any<ISqsQueue>());
        subscriber.Received(1).SubscribeQueueToTopic("eu-west-1", Arg.Is<SqsReadConfiguration>(c => c.PublishEndpoint == "audit" && c.QueueName == "orders"), Arg.Any<ISqsQueue>());
    }

    [Test]
    public async Task The_Queue_Is_Ensured_Before_Any_Topic_Is_Subscribed()
    {
        // Arrange
        var calls = new List<string>();
        var creator = Substitute.For<IVerifyAmazonQueues, ISubscribeQueuesToTopics>();
        var queue = Substitute.For<ISqsQueue>();
        creator.EnsureQueueExists(default, default).ReturnsForAnyArgs(_ => new QueueWithAsyncStartup(
            _ =>
            {
                calls.Add("queue");
                return Task.CompletedTask;
            },
            queue));
        ((ISubscribeQueuesToTopics)creator).SubscribeQueueToTopic(default, default, default).ReturnsForAnyArgs(call =>
        {
            var topic = call.Arg<SqsReadConfiguration>().PublishEndpoint;
            return _ =>
            {
                calls.Add(topic);
                return Task.CompletedTask;
            };
        });

        Configure(q => q.Handling<Order>().SubscribeToTopic(TopicDestination.Named("a")).SubscribeToTopic(TopicDestination.Named("b")), creator);

        Bus.SetGroupSettings(new SubscriptionGroupSettingsBuilder(), new Dictionary<string, SubscriptionGroupConfigBuilder>());

        // Act - startup tasks run before the bus starts reading; stop it as soon as they have.
        using (var cts = new CancellationTokenSource())
        {
            await Bus.StartAsync(cts.Token);
            await cts.CancelAsync();

            try
            {
                await Bus.Completion;
            }
            catch (Exception)
            {
                // Reading from the substituted queue isn't under test.
            }
        }

        // Assert
        calls.ShouldBe(["queue", "a", "b"]);
        ((ISubscribeQueuesToTopics)creator).Received(2).SubscribeQueueToTopic("eu-west-1", Arg.Any<SqsReadConfiguration>(), queue);
    }

    [Test]
    public void A_Custom_Queue_Creator_Ensures_The_Queue_With_Each_Topic()
    {
        // Arrange - a creator that can't subscribe an existing queue.
        var creator = CreateCreator(canSubscribeAnExistingQueue: false);

        // Act
        Configure(q => q.Handling<Order>().SubscribeToTopic<Order>().SubscribeToTopic(TopicDestination.Named("audit")), creator);

        // Assert
        creator.Received(2).EnsureTopicExistsWithQueueSubscribed("eu-west-1", Arg.Any<SqsReadConfiguration>());
        creator.DidNotReceiveWithAnyArgs().EnsureQueueExists(default, default);
    }

    [Test]
    public void A_Topic_In_Another_Account_Is_Subscribed_Cross_Account()
    {
        // Arrange
        var creator = CreateCreator();

        // Act
        Configure(
            q => q
                .Handling<Order>()
                .SubscribeToTopic(TopicDestination.Named("orders"), t => t.WithTopicSourceAccount("123456789012").WithFilterPolicy("{\"tenant\":[\"uk\"]}"))
                .SubscribeToTopic<SimpleMessage>(t => t.WithTopicSourceAccount("210987654321")),
            creator);

        // Assert
        var subscriber = (ISubscribeQueuesToTopics)creator;
        subscriber.Received(1).SubscribeQueueToTopic(
            "eu-west-1",
            Arg.Is<SqsReadConfiguration>(c => c.PublishEndpoint == "orders" && c.TopicSourceAccount == "123456789012" && c.FilterPolicy == "{\"tenant\":[\"uk\"]}"),
            Arg.Any<ISqsQueue>());
        subscriber.Received(1).SubscribeQueueToTopic(
            "eu-west-1",
            Arg.Is<SqsReadConfiguration>(c => c.PublishEndpoint == "simplemessage" && c.TopicSourceAccount == "210987654321" && c.FilterPolicy == null),
            Arg.Any<ISqsQueue>());
    }

    [Test]
    public void The_Same_Topic_Name_In_Two_Accounts_Is_Two_Topics()
    {
        // Act
        Configure(q => q
            .Handling<Order>()
            .SubscribeToTopic(TopicDestination.Named("orders"))
            .SubscribeToTopic(TopicDestination.Named("orders"), t => t.WithTopicSourceAccount("123456789012")));

        // Assert - no duplicate-topic error.
        Bus.MiddlewareMap.Contains("orders", typeof(Order)).ShouldBeTrue();
    }

    [Test]
    public void The_Same_Topic_In_The_Same_Account_Twice_Fails()
    {
        // Act
        var exception = Should.Throw<InvalidOperationException>(() => Configure(q => q
            .Handling<Order>()
            .SubscribeToTopic(TopicDestination.Named("orders"), t => t.WithTopicSourceAccount("123456789012"))
            .SubscribeToTopic(TopicDestination.Named("orders"), t => t.WithTopicSourceAccount("123456789012"))));

        // Assert
        exception.Message.ShouldContain("'orders' in account '123456789012' more than once");
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments(" ")]
    public void A_Blank_Topic_Source_Account_Is_Rejected(string accountId)
    {
        Should.Throw<ArgumentException>(() => Configure(q => q
                .Handling<Order>()
                .SubscribeToTopic(TopicDestination.Named("orders"), t => t.WithTopicSourceAccount(accountId))))
            .ParamName.ShouldBe("accountId");
    }

    [Test]
    [Arguments(null)]
    [Arguments(" ")]
    public void A_Blank_Filter_Policy_In_The_Configure_Callback_Is_Rejected(string filterPolicy)
    {
        Should.Throw<ArgumentException>(() => Configure(q => q
                .Handling<Order>()
                .SubscribeToTopic<Order>(t => t.WithFilterPolicy(filterPolicy))))
            .ParamName.ShouldBe("filterPolicy");
    }

    [Test]
    public void A_Null_Topic_Configure_Callback_Is_Rejected()
    {
        Should.Throw<ArgumentNullException>(() => Configure(q => q
                .Handling<Order>()
                .SubscribeToTopic(TopicDestination.Named("orders"), (Action<MultiTypeTopicSubscriptionBuilder>)null)))
            .ParamName.ShouldBe("configure");

        Should.Throw<ArgumentNullException>(() => Configure(q => q
                .Handling<Order>()
                .SubscribeToTopic<Order>((Action<MultiTypeTopicSubscriptionBuilder>)null)))
            .ParamName.ShouldBe("configure");
    }
}
