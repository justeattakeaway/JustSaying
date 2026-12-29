---
---

# Batch Publishing

Batch publishing allows you to publish multiple messages in a single AWS API call, reducing latency and improving throughput. Call `PublishBatchAsync` on `IMessageBatchPublisher` to publish a batch of messages.

## When to Use Batch Publishing

Use batch publishing when:
- You need to publish multiple messages at once
- You want to reduce the number of AWS API calls
- You're processing bulk data or bulk operations
- Throughput is more important than individual message latency

## PublishBatchAsync

Inject `IMessageBatchPublisher` and call `PublishBatchAsync`:

```csharp
public class OrderController : ControllerBase
{
    private readonly IMessageBatchPublisher _publisher;

    public OrderController(IMessageBatchPublisher publisher)
    {
        _publisher = publisher;
    }

    [HttpPost("bulk-orders")]
    public async Task<IActionResult> CreateBulkOrders(
        [FromBody] IReadOnlyCollection<CustomerOrderModel> orders)
    {
        var messages = orders.Select(order => new OrderPlacedEvent
        {
            OrderId = order.Id,
            Description = order.Description
        }).ToList();

        await _publisher.PublishBatchAsync(messages);

        return Ok();
    }
}
```

:::warning
Before v9 the batch method was also called `PublishAsync`. A v8 call such as `publisher.PublishAsync(messages)` still compiles against v9, but it now binds to the single-message `PublishAsync<TMessage>` and treats the whole list as one message. No publication exists for `List<T>`, so it throws an `InvalidOperationException` at runtime that tells you to call `PublishBatchAsync`. Search your code for `PublishAsync` calls that pass a collection.
:::

`PublishBatchAsync` is also available on `IMessagePublisher` as an extension method. If the publisher doesn't support batches, it publishes the messages one at a time.

## Configuration

Batch publishing uses the same configuration as regular publishing. Configure topics or queues using `Publications`:

```csharp
services.AddJustSaying(config =>
{
    config.Messaging(x => x.WithRegion("us-east-1"));

    config.Publications(x =>
    {
        // This topic supports both single and batch publishing
        x.WithTopic<OrderPlacedEvent>();
    });
});
```

Both `IMessagePublisher` and `IMessageBatchPublisher` are registered automatically when you call `AddJustSaying`.

## Batches with More Than One Message Type

Messages are routed by their runtime type, so one batch can contain several message types. JustSaying groups the batch by the publication each message goes to (its own type's, or [a base type's](/messages/#publishing-to-a-base-type)) and publishes each group to that publication:

```csharp
await batchPublisher.PublishBatchAsync<object>(
[
    new OrderPlacedEvent { OrderId = 1 },
    new OrderCancelledEvent { OrderId = 2 },
]);
```

Each group runs through the [publish middleware](middleware.md) registered for its publication, with only that group's messages in `PublishContext.Messages`. The groups are published concurrently and share the `PublishBatchMetadata` you pass in.

## AWS Batch Limits

### SNS Batch Limits

SNS supports publishing up to **10 messages** per batch request. If you publish more than 10 messages, JustSaying automatically splits them into multiple batch requests.

```csharp
// Automatically split into 3 batch requests (10 + 10 + 5)
var messages = Enumerable.Range(1, 25)
    .Select(i => new OrderPlacedEvent { OrderId = i })
    .ToList();

await publisher.PublishBatchAsync(messages);
```

Use `PublishBatchMetadata.BatchSize` to send smaller batches.

### SQS Batch Limits

SQS also supports up to **10 messages** per batch request with automatic splitting for larger batches.

### Size Limits

AWS also limits the combined size of the messages in a request: to the topic's [maximum message size](../advanced/compression.md#message-size-limits) for SNS (256 KiB by default), and to 1 MiB for SQS. JustSaying splits batches to stay within that too, so ten 100 KiB messages go to a default topic in five requests.

All the messages are serialized before the first request is sent. If one can't be serialized, or is too large on its own, `PublishBatchAsync` throws and none of the messages for that publication are sent.

## Error Handling

Batch publishing can partially fail if some messages succeed and others fail. JustSaying handles this by:

1. Attempting to publish the entire batch
2. If a request fails, retrying that request on its own, so that messages in requests that were already accepted aren't published again
3. If the request still fails, throwing an exception

### Retry Configuration

Configure batch-specific retry behavior in messaging configuration:

```csharp
config.Messaging(x =>
{
    x.WithRegion("us-east-1");

    // Batch-specific retry settings
    x.WithPublishFailureBackoffForBatch(TimeSpan.FromSeconds(2));
    x.WithPublishFailureReattemptsForBatch(3);
});
```

Failures that can't succeed on a retry, such as a message that can't be serialized or is too large, aren't retried. See [Messaging Configuration](../messaging-configuration/README.md) for more retry options.

## Performance Considerations

### Benefits

- **Reduced API Calls**: Publish 10 messages in one request instead of 10 requests
- **Lower Latency**: Total time to publish multiple messages is reduced
- **Cost Savings**: Fewer AWS API calls mean lower costs
- **Higher Throughput**: Process bulk operations faster

### Trade-offs

- **All-or-Nothing**: If one message in a batch fails, the entire batch may fail
- **Larger Payload**: Large messages may need more than one request, as AWS limits the size of each
- **Delayed Feedback**: Individual message publish status is not available immediately

## Complete Example

Here's a complete example from the Restaurant Ordering sample:

```csharp
// Controller endpoint
app.MapPost("api/multi-orders",
    async (IReadOnlyCollection<CustomerOrderModel> orders, IMessageBatchPublisher publisher) =>
    {
        app.Logger.LogInformation("Orders received: {@Orders}", orders);

        // Transform to messages
        var messages = orders.Select(order => new OrderPlacedEvent
        {
            OrderId = Random.Shared.Next(1, 100),
            Description = order.Description
        }).ToList();

        // Publish batch
        await publisher.PublishBatchAsync(messages);

        app.Logger.LogInformation(
            "Orders {@OrderIds} placed",
            messages.Select(x => x.OrderId));

        return Results.Ok();
    });
```

## Single vs Batch Publishing

Both interfaces are available in your services:

```csharp
public class OrderService
{
    private readonly IMessagePublisher _publisher;
    private readonly IMessageBatchPublisher _batchPublisher;

    public OrderService(
        IMessagePublisher publisher,
        IMessageBatchPublisher batchPublisher)
    {
        _publisher = publisher;
        _batchPublisher = batchPublisher;
    }

    public async Task PublishSingleOrder(OrderPlacedEvent order)
    {
        // Single message
        await _publisher.PublishAsync(order);
    }

    public async Task PublishBulkOrders(IEnumerable<OrderPlacedEvent> orders)
    {
        // Multiple messages
        await _batchPublisher.PublishBatchAsync(orders);
    }
}
```

## Best Practices

1. **Use batch publishing for bulk operations**: If you're processing multiple messages at once, always use `IMessageBatchPublisher`
2. **Don't batch unnecessarily**: For single messages, use `IMessagePublisher` instead
3. **Consider message size**: Large messages are sent in more, smaller requests, so [compressing them](../advanced/compression.md) or raising the topic's limit can reduce API calls
4. **Handle partial failures**: Implement appropriate error handling for batch operations
5. **Monitor batch sizes**: Track how many messages you're batching to optimize performance

## See Also

- [Publications Configuration](configuration.md) - Configure topics and queues
- [Messaging Configuration](../messaging-configuration/README.md) - Batch retry configuration
- [Sample Application](../sample-application.md) - Complete batch publishing example
