---
---

# Configuration

Configuring subscription groups consists of firstly defining a group and its configuration, and then assigning queue and topic subscriptions to it. 

**Define a group called `orders`**

```csharp
services.AddJustSaying(config =>
{
    config.Subscriptions(subscriptionConfig =>
    {
        subscriptionConfig.WithSubscriptionGroup("orders",
            groupConfig =>
            {
                // configure here!
            });
...
```

**Assign queue and topic subscriptions to `orders`**

```csharp
...
    subscriptionConfig.ForTopic<OrderReadyEvent>(topicConfig =>
    {
        topicConfig.WithSubscriptionGroup("orders");
    });

    subscriptionConfig.ForQueue("order-commands", queueConfig => queueConfig
        .WithSubscriptionGroup("orders")
        .Handling<PlaceOrder>()
        .Handling<CancelOrder>());
...
```

## Options

There are `WithXxx` methods available on `groupConfig` to configure this subscription group. Defaults for every group can be set with `subscriptionConfig.WithDefaults(...)`, using the equivalent `WithDefaultXxx` methods (for example `WithDefaultConcurrencyLimit`).

#### `WithPrefetch`

The most messages JustSaying asks SQS for in one receive call, up to the SQS maximum of 10. Defaults to 10. JustSaying asks for fewer when the group has less room (see [How many messages a group holds](#how-many-messages-a-group-holds)), so lowering this is rarely needed.

#### `WithBufferSize` and `WithMultiplexerCapacity` (obsolete)

These sized fixed buffers between SQS and the handlers. They have no effect from v9, as a group now decides how many messages to hold from how fast its handlers run, and will be removed in a future major version.

#### `WithConcurrencyLimit`

Specifies the maximum number of workers that may process messages concurrently from this subscription group. Defaults to `4 * Environment.ProcessorCount`.

Pass `ConcurrencyLimitType.MessagesPerSecond` as a second argument to limit the number of messages handled per second instead: `WithConcurrencyLimit(50, ConcurrencyLimitType.MessagesPerSecond)`.

#### `WithReceiveMessagesWaitTime`

Specifies the long polling duration that the `IMessageReceiveBuffer` will wait for messages to become available from SQS before trying again. Defaults to 20 seconds. Setting this to 0 will disable long polling from SQS, as per [the docs](https://docs.aws.amazon.com/AWSSimpleQueueService/latest/SQSDeveloperGuide/sqs-short-and-long-polling.html#sqs-long-polling).

#### `WithReceiveBufferReadTimeout`

Specifies how long the `IMessageReceiveBuffer` should wait to get a response from SQS when downloading messages. If this duration is reached without a response, this operation will be cancelled and a new one started. The default is 5 minutes.

#### `WithVisibilityRenewal`

Whether JustSaying keeps extending the [visibility timeout](https://docs.aws.amazon.com/AWSSimpleQueueService/latest/SQSDeveloperGuide/sqs-visibility-timeout.html) of the messages it holds, whether they are waiting for a handler or being handled, so that SQS doesn't give them to another consumer while a handler may still finish them. On by default.

JustSaying renews a message's visibility when a third of its visibility timeout remains, setting it to the queue's visibility timeout again. It stops when the message is deleted, when middleware such as back-off sets its visibility, or when the handler finishes. Renewal needs to know the queue's visibility timeout. JustSaying knows it for a queue it owns; for a queue given by URL or ARN, it reads it when the bus starts, or uses the one declared with [`WithVisibilityTimeout`](/subscriptions/configuration/forqueue#configuration-options). If it can't be read (for example without `sqs:GetQueueAttributes` on the queue), the queue's messages aren't renewed, and JustSaying warns on startup. Renewing needs `sqs:ChangeMessageVisibility`; when SQS denies it, JustSaying warns once a minute and carries on renewing the group's other queues.

Renewal runs on the .NET thread pool, like the rest of JustSaying. If handlers block threads, for example by waiting synchronously on asynchronous work, a starved pool can delay renewals until leases run out and SQS delivers the messages again. JustSaying warns when renewals run late, and the `justsaying.visibility.renewal.margin` metric shows how close they come. Prefer handlers that don't block; if some must, raise the pool's minimum with `ThreadPool.SetMinThreads`, or give the queue a longer visibility timeout.

#### `WithMaxVisibilityRenewal`

How long JustSaying may keep renewing a message's visibility, counted from when it was received, so a handler that never finishes can't hold a message for ever. Once another full visibility timeout would pass this limit, renewal stops and SQS makes the message visible again when its current lease runs out. Defaults to 15 minutes; at most 12 hours, the SQS limit.

## How many messages a group holds

A subscription group only receives messages it expects to start handling soon. Messages waiting in memory use up their visibility timeout; if they wait too long, SQS delivers them again, so a handler runs twice and the message moves towards the error queue even though it was handled.

Each group allows its concurrency limit plus some headroom to be received and not yet handled. The headroom is sized so that a message waits no more than about a quarter of the shortest visibility timeout of the group's queues: with 8 workers, a 30 second visibility timeout and handlers averaging 3 seconds, a group holds 8 + 8 × 7.5 ÷ 3 = 28 messages. Fast handlers get up to 100 messages of headroom; handlers that take longer than the target wait get none. Until a handler has finished, a group holds its concurrency limit plus one prefetch. A group with a `MessagesPerSecond` limit holds what that rate handles in the target wait, and at least one prefetch.

The `justsaying.receive.target` gauge reports each group's current figure; see [OpenTelemetry](/messaging-configuration/opentelemetry#subscription-group-metrics) for the metrics that show whether messages are waiting too long.

