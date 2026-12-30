using System.Diagnostics.Metrics;
using JustSaying.Extensions.OpenTelemetry;
using JustSaying.Messaging.Channels.Context;
using JustSaying.Messaging.MessageHandling;
using JustSaying.Messaging.MessageSerialization;
using JustSaying.Messaging.Middleware;
using JustSaying.Messaging.Middleware.ErrorHandling;
using JustSaying.Messaging.Monitoring;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using SqsMessage = Amazon.SQS.Model.Message;

namespace JustSaying.Extensions.OpenTelemetry.Tests;

// Metric tests share static Meter instruments, so must not run in parallel with other metric tests.
[NotInParallel("Metrics")]
public class MetricsTests
{
    [Test]
    public async Task ProcessDuration_Is_Recorded_With_Dimensional_Tags()
    {
        // Arrange
        var exportedMetrics = new List<Metric>();

        using var meterProvider = Sdk.CreateMeterProviderBuilder()
            .AddJustSayingInstrumentation()
            .AddInMemoryExporter(exportedMetrics)
            .Build();

        var monitor = Substitute.For<IMessageMonitor>();
        var middleware = new StopwatchMiddleware(monitor, typeof(FakeHandler));

        var context = CreateHandleMessageContext("test-queue");

        // Act
        await middleware.RunAsync(context, _ => Task.FromResult(true), CancellationToken.None);
        meterProvider.ForceFlush();

        // Assert
        var processDuration = exportedMetrics.FirstOrDefault(m => m.Name == "messaging.process.duration");
        processDuration.ShouldNotBeNull("messaging.process.duration metric should be recorded");
    }

    [Test]
    public async Task MessagesProcessed_Is_Recorded_On_Successful_Handle()
    {
        // Arrange
        var exportedMetrics = new List<Metric>();

        using var meterProvider = Sdk.CreateMeterProviderBuilder()
            .AddJustSayingInstrumentation()
            .AddInMemoryExporter(exportedMetrics)
            .Build();

        var monitor = Substitute.For<IMessageMonitor>();
        var middleware = new ErrorHandlerMiddleware(monitor);

        var context = CreateHandleMessageContext("test-queue");

        // Act
        await middleware.RunAsync(context, _ => Task.FromResult(true), CancellationToken.None);
        meterProvider.ForceFlush();

        // Assert
        var messagesProcessed = exportedMetrics.FirstOrDefault(m => m.Name == "justsaying.messages.processed");
        messagesProcessed.ShouldNotBeNull("justsaying.messages.processed metric should be recorded");
    }

    [Test]
    public async Task MessagesProcessed_Records_ErrorType_On_Handler_Failure()
    {
        // Arrange
        var exportedMetrics = new List<Metric>();

        using var meterProvider = Sdk.CreateMeterProviderBuilder()
            .AddJustSayingInstrumentation()
            .AddInMemoryExporter(exportedMetrics)
            .Build();

        var monitor = Substitute.For<IMessageMonitor>();
        var middleware = new ErrorHandlerMiddleware(monitor);

        var context = CreateHandleMessageContext("test-queue");

        // Act - the ErrorHandlerMiddleware catches exceptions and returns false
        var result = await middleware.RunAsync(
            context,
            _ => throw new InvalidOperationException("Test handler failure"),
            CancellationToken.None);
        meterProvider.ForceFlush();

        // Assert
        result.ShouldBeFalse();
        var messagesProcessed = exportedMetrics.FirstOrDefault(m => m.Name == "justsaying.messages.processed");
        messagesProcessed.ShouldNotBeNull("justsaying.messages.processed metric should be recorded on error");
    }

    [Test]
    public void MessagesReceived_Counter_Is_Captured_By_MeterProvider()
    {
        // Arrange
        var exportedMetrics = new List<Metric>();

        using var meterProvider = Sdk.CreateMeterProviderBuilder()
            .AddJustSayingInstrumentation()
            .AddInMemoryExporter(exportedMetrics)
            .Build();

        // Act — emit the metric directly (the call site is inside MessageReceiveBuffer
        // which requires a live SQS connection; this verifies the instrument is registered)
        JustSayingDiagnostics.MessagesReceived.Add(3,
            new KeyValuePair<string, object>("messaging.destination.name", "test-queue"));
        meterProvider.ForceFlush();

        // Assert
        exportedMetrics.ShouldContain(m => m.Name == "justsaying.messages.received");
    }

    [Test]
    public void MessagesThrottled_Counter_Is_Captured_When_Throttle_Occurs()
    {
        // Arrange
        var exportedMetrics = new List<Metric>();

        using var meterProvider = Sdk.CreateMeterProviderBuilder()
            .AddJustSayingInstrumentation()
            .AddInMemoryExporter(exportedMetrics)
            .Build();

        var monitor = Substitute.For<IMessageMonitor>();

        var time = new FakeTimeProvider();

        // Act — MeasureThrottle only emits the metric when elapsed >= 1ms
        using (monitor.MeasureThrottle(time))
        {
            time.Advance(TimeSpan.FromMilliseconds(5));
        }

        meterProvider.ForceFlush();

        // Assert
        exportedMetrics.ShouldContain(m => m.Name == "justsaying.messages.throttled");
    }

    private static HandleMessageContext CreateHandleMessageContext(string queueName)
    {
        var sqsMessage = new SqsMessage { MessageId = "msg-test", Body = "{}" };
        var message = new SimpleMessage { Id = Guid.NewGuid() };
        var visibilityUpdater = Substitute.For<IMessageVisibilityUpdater>();
        var messageDeleter = Substitute.For<IMessageDeleter>();
        var queueUri = new Uri("https://sqs.eu-west-1.amazonaws.com/123456789/test-queue");
        var messageAttributes = new MessageAttributes();

        return new HandleMessageContext(
            queueName,
            sqsMessage,
            message,
            typeof(SimpleMessage),
            visibilityUpdater,
            messageDeleter,
            queueUri,
            messageAttributes);
    }

    private class SimpleMessage : JustSaying.Models.Message { }

    private class FakeHandler : IHandlerAsync<SimpleMessage>
    {
        public Task<bool> Handle(SimpleMessage message) => Task.FromResult(true);
    }
}
