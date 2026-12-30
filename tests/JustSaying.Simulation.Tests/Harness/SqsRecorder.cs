using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json.Nodes;
using Amazon;
using Amazon.SimpleNotificationService;
using Amazon.SQS;
using Amazon.SQS.Model;
using InMemoryAws;
using JustSaying.AwsTools;

namespace JustSaying.Simulation.Tests.Harness;

public sealed record ReceiveEvent(TimeSpan At, string Consumer, string Queue, int Seq, string Handle, int ReceiveCount);

public sealed record HandlerEvent(TimeSpan Start, TimeSpan End, string Consumer, int Seq, string Handle);

public sealed record DeleteEvent(TimeSpan At, string Handle);

/// <summary>
/// Everything a simulation observed, timestamped on the virtual clock.
/// </summary>
public sealed class SqsRecorder(TimeProvider clock)
{
    private readonly long _origin = clock.GetTimestamp();

    public ConcurrentQueue<ReceiveEvent> Receives { get; } = new();

    public ConcurrentQueue<HandlerEvent> Handlers { get; } = new();

    public ConcurrentQueue<DeleteEvent> Deletes { get; } = new();

    public ConcurrentDictionary<string, int> ApiCalls { get; } = new();

    /// <summary>Gets or sets the simulated network round trip added to every receive.</summary>
    public TimeSpan ReceiveLatency { get; set; }

    public TimeProvider Clock => clock;

    public TimeSpan Now => clock.GetElapsedTime(_origin);

    public void Count(string action) => ApiCalls.AddOrUpdate(action, 1, (_, n) => n + 1);

    public static int SeqFromBody(string body)
    {
        var envelope = JsonNode.Parse(body)!;
        var inner = JsonNode.Parse(envelope["Message"]!.GetValue<string>())!;
        return (inner["Seq"] ?? inner["seq"])!.GetValue<int>();
    }
}

/// <summary>
/// A client factory whose SQS clients record what a consumer received and deleted.
/// </summary>
public sealed class RecordingClientFactory(InMemoryAwsCloud cloud, SqsRecorder recorder, string consumer) : IAwsClientFactory
{
    public IAmazonSimpleNotificationService GetSnsClient(RegionEndpoint region) => cloud.CreateSnsClient(region?.SystemName);

    public IAmazonSQS GetSqsClient(RegionEndpoint region)
    {
        var proxy = DispatchProxy.Create<IAmazonSQS, RecordingSqsProxy>();
        ((RecordingSqsProxy)(object)proxy).Init(cloud.CreateSqsClient(region?.SystemName), recorder, consumer);
        return proxy;
    }
}

public class RecordingSqsProxy : DispatchProxy
{
    private IAmazonSQS _inner = null!;
    private SqsRecorder _recorder = null!;
    private string _consumer = null!;

    internal void Init(IAmazonSQS inner, SqsRecorder recorder, string consumer)
    {
        _inner = inner;
        _recorder = recorder;
        _consumer = consumer;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var name = targetMethod!.Name;
        switch (name)
        {
            case nameof(IAmazonSQS.ReceiveMessageAsync):
                _recorder.Count("ReceiveMessage");
                return ReceiveAsync((ReceiveMessageRequest)args![0]!, (CancellationToken)args[^1]!);

            case nameof(IAmazonSQS.DeleteMessageAsync):
                _recorder.Count("DeleteMessage");
                _recorder.Deletes.Enqueue(new DeleteEvent(
                    _recorder.Now,
                    args![0] is DeleteMessageRequest d ? d.ReceiptHandle : (string)args[1]!));
                break;

            case nameof(IAmazonSQS.ChangeMessageVisibilityAsync):
                _recorder.Count("ChangeMessageVisibility");
                break;

            case nameof(IAmazonSQS.ChangeMessageVisibilityBatchAsync):
                _recorder.Count("ChangeMessageVisibilityBatch");
                break;
        }

        try
        {
            return targetMethod.Invoke(_inner, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            throw ex.InnerException;
        }
    }

    private async Task<ReceiveMessageResponse> ReceiveAsync(ReceiveMessageRequest request, CancellationToken cancellationToken)
    {
        if (_recorder.ReceiveLatency > TimeSpan.Zero)
        {
            await Task.Delay(_recorder.ReceiveLatency, _recorder.Clock, cancellationToken).ConfigureAwait(false);
        }

        var response = await _inner.ReceiveMessageAsync(request, cancellationToken).ConfigureAwait(false);
        var queue = request.QueueUrl.TrimEnd('/').Split('/')[^1];
        var at = _recorder.Now;

        foreach (var message in response.Messages ?? [])
        {
            message.Attributes.TryGetValue("ApproximateReceiveCount", out var receiveCount);
            _recorder.Receives.Enqueue(new ReceiveEvent(
                at,
                _consumer,
                queue,
                SqsRecorder.SeqFromBody(message.Body),
                message.ReceiptHandle,
                int.TryParse(receiveCount, out var n) ? n : 0));
        }

        return response;
    }
}
