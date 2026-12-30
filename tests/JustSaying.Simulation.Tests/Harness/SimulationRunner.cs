using System.Diagnostics;
using System.Text.Json;
using Amazon.SQS;
using Amazon.SQS.Model;
using InMemoryAws;
using JustSaying.Fluent;
using JustSaying.Messaging.MessageHandling;
using JustSaying.Messaging.MessageSerialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace JustSaying.Simulation.Tests.Harness;

public sealed class WorkMessage
{
    public int Seq { get; set; }
}

public sealed record ConsumerIdentity(string Name);

/// <summary>
/// A handler that "works" for the scenario's handler time on the virtual clock, and records the
/// receipt handle of the copy it handled.
/// </summary>
public sealed class WorkHandler(
    SqsRecorder recorder,
    Scenario scenario,
    ConsumerIdentity consumer,
    IMessageContextAccessor accessor) : IHandlerAsync<WorkMessage>
{
    public async Task<bool> Handle(WorkMessage message)
    {
        var handle = accessor.MessageContext!.Message.ReceiptHandle;
        var start = recorder.Now;
        await Task.Delay(scenario.HandlerTimeFor(message.Seq), recorder.Clock).ConfigureAwait(false);
        recorder.Handlers.Enqueue(new HandlerEvent(start, recorder.Now, consumer.Name, message.Seq, handle));
        return true;
    }
}

/// <summary>
/// Runs a <see cref="Scenario"/> against InMemoryAws with every clock (SQS, JustSaying and the
/// handlers) on one <see cref="SimulatedTimeProvider"/>.
/// </summary>
public static class SimulationRunner
{
    private const string Region = "eu-west-1";
    private const string Group = "simulation";

    public static async Task<SimulationResult> RunAsync(Scenario scenario, ILoggerFactory? loggerFactory = null)
    {
        var wall = Stopwatch.StartNew();
        var clock = new SimulatedTimeProvider();
        var driver = new VirtualTimeDriver(clock);
        var cloud = new InMemoryAwsCloud { TimeProvider = clock };
        var recorder = new SqsRecorder(clock) { ReceiveLatency = scenario.ReceiveLatency };
        var queueNames = Enumerable.Range(0, scenario.Queues).Select(i => $"sim-{i}").ToArray();

        var providers = new List<ServiceProvider>();
        using var stop = new CancellationTokenSource();

        try
        {
            var queueArns = scenario.Addressing == QueueAddressing.Named
                ? null
                : await CreateQueuesAsync(cloud.CreateSqsClient(Region), queueNames, scenario);

            for (int i = 0; i < scenario.Consumers; i++)
            {
                var provider = BuildConsumer(scenario, cloud, clock, recorder, queueNames, queueArns, $"consumer-{i}", loggerFactory);
                providers.Add(provider);
            }

            // Start every bus: this creates the queues, then starts receiving from them.
            foreach (var provider in providers)
            {
                await provider.GetRequiredService<IMessagingBus>().StartAsync(stop.Token);
            }

            var sqs = cloud.CreateSqsClient(Region);
            var queueUrls = await SeedAsync(sqs, queueNames, scenario);
            var seededAt = recorder.Now;

            bool drained = await driver.RunUntilAsync(() => IsEmpty(sqs, queueUrls), scenario.TimeLimit);
            var drainedAt = recorder.Now;

            await stop.CancelAsync();
            driver.Settle();

            var deadLettered = await ReadDeadLettersAsync(sqs, queueNames);

            return Summarise(scenario, recorder, seededAt, drainedAt, !drained, deadLettered, wall.Elapsed, driver.Steps);
        }
        finally
        {
            foreach (var provider in providers)
            {
                await provider.DisposeAsync();
            }
        }
    }

    private static ServiceProvider BuildConsumer(
        Scenario scenario,
        InMemoryAwsCloud cloud,
        SimulatedTimeProvider clock,
        SqsRecorder recorder,
        string[] queueNames,
        string[]? queueArns,
        string consumer,
        ILoggerFactory? loggerFactory)
    {
        var services = new ServiceCollection();

        if (loggerFactory is not null)
        {
            services.AddSingleton(loggerFactory);
        }
        else
        {
            services.AddLogging(l => l.SetMinimumLevel(LogLevel.None));
        }

        return services
            .AddSingleton(recorder)
            .AddSingleton(scenario)
            .AddSingleton(new ConsumerIdentity(consumer))
            .AddJustSaying(builder =>
            {
                builder.WithTimeProvider(clock);
                builder.Client(c => c.WithClientFactory(() => new RecordingClientFactory(cloud, recorder, consumer)));
                builder.Messaging(m => m.WithRegion(Region));
                builder.Subscriptions(sub =>
                {
                    if (queueArns is not null)
                    {
                        foreach (var queueArn in queueArns)
                        {
                            sub.ForQueueArn<WorkMessage>(queueArn, q =>
                            {
                                q.WithSubscriptionGroup(Group);
                                if (scenario.Addressing == QueueAddressing.ArnWithDeclaredVisibilityTimeout)
                                {
                                    q.WithVisibilityTimeout(scenario.VisibilityTimeout);
                                }
                            });
                        }
                    }

                    foreach (var queueName in queueArns is null ? queueNames : [])
                    {
                        sub.ForQueue<WorkMessage>(
                            QueueDestination.Named(queueName, q => q
                                .WithVisibilityTimeout(scenario.VisibilityTimeout)
                                .WithRetriesBeforeErrorQueue(scenario.MaxReceiveCount)),
                            q => q.WithSubscriptionGroup(Group));
                    }

                    sub.WithSubscriptionGroup(Group, g =>
                    {
                        g.WithConcurrencyLimit(scenario.ConcurrencyLimit);
                        scenario.ConfigureGroup?.Invoke(g);
                    });
                });
            })
            .AddJustSayingHandler<WorkMessage, WorkHandler>()
            .BuildServiceProvider();
    }

    /// <summary>
    /// Creates the queues, with their error queues, as infrastructure provisioned outside the
    /// application would, and returns their ARNs.
    /// </summary>
    private static async Task<string[]> CreateQueuesAsync(IAmazonSQS sqs, string[] queueNames, Scenario scenario)
    {
        var arns = new List<string>();

        foreach (var queueName in queueNames)
        {
            var errorUrl = (await sqs.CreateQueueAsync(queueName + "_error")).QueueUrl;
            var errorArn = (await sqs.GetQueueAttributesAsync(errorUrl, ["QueueArn"])).QueueARN;
            var redrivePolicy = JsonSerializer.Serialize(new { deadLetterTargetArn = errorArn, maxReceiveCount = scenario.MaxReceiveCount });

            var url = (await sqs.CreateQueueAsync(new CreateQueueRequest
            {
                QueueName = queueName,
                Attributes = new Dictionary<string, string>
                {
                    ["VisibilityTimeout"] = ((int)scenario.VisibilityTimeout.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["RedrivePolicy"] = redrivePolicy,
                },
            })).QueueUrl;

            arns.Add((await sqs.GetQueueAttributesAsync(url, ["QueueArn"])).QueueARN);
        }

        return [.. arns];
    }

    private static async Task<List<string>> SeedAsync(IAmazonSQS sqs, string[] queueNames, Scenario scenario)
    {
        var subject = new GenericMessageSubjectProvider().GetSubjectForType(typeof(WorkMessage));
        var urls = new List<string>();
        int seq = 0;

        foreach (var queueName in queueNames)
        {
            var url = (await sqs.GetQueueUrlAsync(queueName)).QueueUrl;
            urls.Add(url);

            for (int i = 0; i < scenario.MessagesPerQueue; i += 10)
            {
                var entries = Enumerable.Range(0, Math.Min(10, scenario.MessagesPerQueue - i)).Select(_ =>
                {
                    int n = seq++;
                    var inner = JsonSerializer.Serialize(new WorkMessage { Seq = n });
                    var body = JsonSerializer.Serialize(new { Subject = subject, Message = inner });
                    return new SendMessageBatchRequestEntry(n.ToString(System.Globalization.CultureInfo.InvariantCulture), body);
                }).ToList();

                await sqs.SendMessageBatchAsync(url, entries);
            }
        }

        return urls;
    }

    private static bool IsEmpty(IAmazonSQS sqs, List<string> queueUrls)
    {
        foreach (var url in queueUrls)
        {
            var attributes = sqs.GetQueueAttributesAsync(url, ["ApproximateNumberOfMessages", "ApproximateNumberOfMessagesNotVisible"])
                .GetAwaiter()
                .GetResult();

            if (attributes.ApproximateNumberOfMessages + attributes.ApproximateNumberOfMessagesNotVisible > 0)
            {
                return false;
            }
        }

        return true;
    }

    private static async Task<List<int>> ReadDeadLettersAsync(IAmazonSQS sqs, string[] queueNames)
    {
        var seqs = new List<int>();

        foreach (var queueName in queueNames)
        {
            var url = (await sqs.GetQueueUrlAsync(queueName + "_error")).QueueUrl;
            while (true)
            {
                var response = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest(url)
                {
                    MaxNumberOfMessages = 10,
                    VisibilityTimeout = 43_200,
                    WaitTimeSeconds = 0,
                });

                if (response.Messages is not { Count: > 0 })
                {
                    break;
                }

                seqs.AddRange(response.Messages.Select(m => SqsRecorder.SeqFromBody(m.Body)));
            }
        }

        return seqs;
    }

    private static SimulationResult Summarise(
        Scenario scenario,
        SqsRecorder recorder,
        TimeSpan seededAt,
        TimeSpan drainedAt,
        bool timedOut,
        List<int> deadLettered,
        TimeSpan wallTime,
        long steps)
    {
        var receives = recorder.Receives.ToList();
        var handlers = recorder.Handlers.ToList();
        var deletes = recorder.Deletes.ToList();

        var handlerByHandle = handlers.GroupBy(h => h.Handle).ToDictionary(g => g.Key, g => g.First());
        var receiveByHandle = receives.GroupBy(r => r.Handle).ToDictionary(g => g.Key, g => g.First());
        var receivesBySeq = receives.GroupBy(r => r.Seq).ToDictionary(g => g.Key, g => g.OrderBy(r => r.At).ToList());
        var handledSeqs = handlers.Select(h => h.Seq).ToHashSet();
        var deadLetteredSet = deadLettered.ToHashSet();

        // Until JustSaying renews leases, a lease lapses VT after receipt. Once anything extends
        // visibility, only a later receive of the same message proves the lease was lost.
        bool visibilityExtended = recorder.ApiCalls.Keys.Any(k => k.StartsWith("ChangeMessageVisibility", StringComparison.Ordinal));

        bool Lapsed(ReceiveEvent receive, TimeSpan by) =>
            receivesBySeq[receive.Seq].Any(o => o.At > receive.At && o.At < by)
            || (!visibilityExtended && by - receive.At > scenario.VisibilityTimeout);

        var waits = new List<TimeSpan>();
        var waiting = new List<(TimeSpan From, TimeSpan To)>();
        int lapsedBefore = 0, lapsedDuring = 0;

        foreach (var receive in receives)
        {
            if (handlerByHandle.TryGetValue(receive.Handle, out var handler))
            {
                waits.Add(handler.Start - receive.At);
                waiting.Add((receive.At, handler.Start));

                if (Lapsed(receive, handler.Start))
                {
                    lapsedBefore++;
                }
                else if (Lapsed(receive, handler.End))
                {
                    lapsedDuring++;
                }
            }
            else
            {
                lapsedBefore++;
                var next = receivesBySeq[receive.Seq].FirstOrDefault(o => o.At > receive.At);
                waiting.Add((receive.At, next?.At ?? drainedAt));
            }
        }

        int staleDeletes = deletes.Count(d =>
            receiveByHandle.TryGetValue(d.Handle, out var r)
            && receivesBySeq[r.Seq].Any(o => o.At > r.At && o.At < d.At));

        waits.Sort();
        TimeSpan Percentile(double p) => waits.Count == 0
            ? TimeSpan.Zero
            : waits[Math.Min(waits.Count - 1, (int)Math.Ceiling(p * waits.Count) - 1)];

        return new SimulationResult
        {
            Scenario = scenario.Name,
            Published = scenario.Published,
            TimedOut = timedOut,
            DrainTime = drainedAt - seededAt,
            WallTime = wallTime,
            DriverSteps = steps,
            UniqueHandled = handledSeqs.Count,
            HandlerInvocations = handlers.Count,
            Receives = receives.Count,
            Redeliveries = receives.Count - receivesBySeq.Count,
            LeasesLapsedBeforeHandling = lapsedBefore,
            LeasesLapsedDuringHandling = lapsedDuring,
            StaleDeletes = staleDeletes,
            DeadLettered = deadLetteredSet.Count,
            DeadLetteredButHandled = deadLetteredSet.Count(handledSeqs.Contains),
            DeadLetteredNeverHandled = deadLetteredSet.Count(s => !handledSeqs.Contains(s)),
            WaitP95 = Percentile(0.95),
            WaitMax = waits.Count == 0 ? TimeSpan.Zero : waits[^1],
            PeakBuffered = PeakConcurrent(waiting),
            ApiCalls = recorder.ApiCalls.ToDictionary(k => k.Key, k => k.Value),
        };
    }

    private static int PeakConcurrent(List<(TimeSpan From, TimeSpan To)> intervals)
    {
        var edges = intervals
            .Where(i => i.To > i.From)
            .SelectMany(i => new[] { (At: i.From, Delta: 1), (At: i.To, Delta: -1) })
            .OrderBy(e => e.At)
            .ThenBy(e => e.Delta);

        int current = 0, peak = 0;
        foreach (var edge in edges)
        {
            current += edge.Delta;
            peak = Math.Max(peak, current);
        }

        return peak;
    }
}
