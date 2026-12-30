using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;

namespace JustSaying.Messaging.Monitoring;

/// <summary>
/// Provides the <see cref="ActivitySource"/> and <see cref="Meter"/> used by JustSaying
/// for OpenTelemetry-compatible distributed tracing and metrics.
/// </summary>
public static class JustSayingDiagnostics
{
    /// <summary>
    /// The name of the <see cref="ActivitySource"/> used by JustSaying.
    /// </summary>
    public const string ActivitySourceName = "JustSaying";

    /// <summary>
    /// The name of the <see cref="Meter"/> used by JustSaying.
    /// </summary>
    public const string MeterName = "JustSaying";

    private static readonly string Version =
        typeof(JustSayingDiagnostics).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "0.0.0";

    /// <summary>
    /// Gets the <see cref="System.Diagnostics.ActivitySource"/> used by JustSaying for distributed tracing.
    /// </summary>
    public static ActivitySource ActivitySource { get; } = new(ActivitySourceName, Version);

    /// <summary>
    /// Gets the <see cref="System.Diagnostics.Metrics.Meter"/> used by JustSaying for metrics.
    /// </summary>
    public static Meter Meter { get; } = new(MeterName, Version);

    internal static readonly Counter<long> ClientSentMessages =
        Meter.CreateCounter<long>("messaging.client.sent.messages", unit: "{message}", description: "Number of messages a producer attempted to send.");

    internal static readonly Histogram<double> ClientOperationDuration =
        Meter.CreateHistogram<double>("messaging.client.operation.duration", unit: "s", description: "Duration of messaging operation initiated by a producer or consumer client.");

    internal static readonly Counter<long> MessagesReceived =
        Meter.CreateCounter<long>("justsaying.messages.received", unit: "{message}", description: "Number of messages received from SQS.");

    internal static readonly Histogram<double> ProcessDuration =
        Meter.CreateHistogram<double>("messaging.process.duration", unit: "s", description: "Duration of processing operation.");

    internal static readonly Counter<long> MessagesProcessed =
        Meter.CreateCounter<long>("justsaying.messages.processed", unit: "{message}", description: "Number of messages processed by handlers.");

    internal static readonly Counter<long> MessagesThrottled =
        Meter.CreateCounter<long>("justsaying.messages.throttled", unit: "{event}", description: "Number of times message receiving was throttled.");

    // Subscriber flow. Each is tagged with the subscription group and, except for the receive
    // target, the queue.

    internal const string SubscriptionGroupTag = "justsaying.subscription_group";
    internal const string DestinationNameTag = "messaging.destination.name";

    internal static readonly UpDownCounter<long> MessagesBuffered =
        Meter.CreateUpDownCounter<long>("justsaying.messages.buffered", unit: "{message}", description: "Messages received from SQS that have not yet been given to a handler.");

    internal static readonly UpDownCounter<long> MessagesInFlight =
        Meter.CreateUpDownCounter<long>("justsaying.messages.in_flight", unit: "{message}", description: "Messages being handled.");

    internal static readonly Histogram<double> MessageWaitDuration =
        Meter.CreateHistogram<double>("justsaying.message.wait.duration", unit: "s", description: "Time from a message being received to a handler starting on it.");

    internal static readonly Histogram<double> MessageLeaseUsed =
        Meter.CreateHistogram<double>("justsaying.message.lease.used", unit: "1", description: "Fraction of a message's visibility timeout used up before a handler started on it.");

    internal static readonly Counter<long> MessageLeasesLost =
        Meter.CreateCounter<long>("justsaying.message.lease.lost", unit: "{message}", description: "Messages whose visibility timeout lapsed before they were handled and deleted, so SQS may deliver them again.");

    internal static readonly Histogram<long> MessageReceiveCount =
        Meter.CreateHistogram<long>("justsaying.message.receive_count", unit: "{receive}", description: "How many times SQS had delivered a message (ApproximateReceiveCount) when a handler started on it.");

    internal static readonly Counter<long> VisibilityRenewals =
        Meter.CreateCounter<long>("justsaying.visibility.renewals", unit: "{message}", description: "Visibility timeout extensions made for messages that were still buffered or being handled.");

    internal static readonly Histogram<double> VisibilityRenewalMargin =
        Meter.CreateHistogram<double>("justsaying.visibility.renewal.margin", unit: "s", description: "How long a message's lease still had to run when SQS confirmed its renewal. Near or below zero, renewals are running late.");

    internal static readonly Histogram<long> ReceiveRequested =
        Meter.CreateHistogram<long>("justsaying.receive.requested", unit: "{message}", description: "Number of messages asked for in each receive.");
}
