# Migrating to JustSaying v9

> Draft — accumulates the breaking changes as the v9 work lands. Becomes the v9 release notes / docs migration page when v9 ships.

## Dropping the `Message` base-class constraint

The public APIs no longer require messages to derive from `JustSaying.Models.Message`. Every API that was `where T : Message` is now `where T : class`, so you can publish and handle any reference type.

- `Message` still exists and works unchanged, and message classes that derive from it need no changes.
- You may now use plain DTOs, records, or types from other libraries as messages.
- This includes the container registration helpers: `AddJustSayingHandler<TMessage, THandler>` and `AddJustSayingHandlers<TMessage>` (Microsoft DI) and `Registry.AddJustSayingHandler<TMessage, THandler>` (StructureMap) are now `where TMessage : class`.

### Extension points that took a `Message` now take an `object`

Widening the constraint means the *framework's* callbacks can no longer promise a `Message`. If you implement or configure any of these, the signature has changed and your code needs a source update — even if all your messages still derive from `Message`:

| Extension point | v8 | v9 |
| --- | --- | --- |
| `IMessageMonitor.Handled` | `Handled(Message message)` | `Handled(object message)` |
| `IMessageBackoffStrategy.GetBackoffDuration` | `(Message message, int approximateReceiveCount, Exception lastException = null)` | `(object message, int approximateReceiveCount, Exception lastException = null)` |
| `IPublishConfiguration.MessageResponseLogger` (and `MessagingConfigurationBuilder.WithMessageResponseLogger`) | `Action<MessageResponse, Message>` | `Action<MessageResponse, object>` |
| `IPublishBatchConfiguration.MessageBatchResponseLogger` (and `MessagingConfigurationBuilder.WithMessageResponseLogger`) | `Action<MessageBatchResponse, IReadOnlyCollection<Message>>` | `Action<MessageBatchResponse, IReadOnlyCollection<object>>` |
| `SnsWriteConfiguration.HandleException` | `Func<Exception, Message, bool>` | `Func<Exception, object, bool>` |
| `SnsWriteConfigurationBuilder.WithErrorHandler` (removed; see [Destinations are values](#destinations-are-values-topicdestination-and-queuedestination)) | `Func<Exception, Message, bool>` | `TopicPublicationBuilder<T>.WithExceptionHandler`: `Func<Exception, T, bool>` |
| `TopicAddressPublicationBuilder<T>.WithExceptionHandler` / `WithTopicAddress` (the class is removed; `WithTopicArn<T>`'s lambda now gets a `TopicPublicationBuilder<T>`) | `Message`-typed delegates | `T`-typed delegates |
| `TopicPublicationBuilder<T>.WithTopicName` | `Func<Message, string>` | `Func<T, string>` |

The per-publication builders are now typed on their own `T` rather than `object`, so those delegates get *more* specific: a `Func<Exception, OrderPlaced, bool>` no longer needs a cast.

Implementations usually just need the parameter type widening; where you relied on `Message` members, pattern match first:

```csharp
public void Handled(object message)
{
    if (message is Message typed)
    {
        _metrics.Record(typed.Id);
    }
}
```

Explicitly typed lambdas need the same treatment — `(Exception ex, Message m) => ...` becomes `(Exception ex, object m) => ...`. Lambdas written with inferred parameters (`(ex, m) => ...`) continue to compile unchanged, except where an overload makes them ambiguous: `WithExceptionHandler` takes either a single-message or a batch handler, so `(ex, m) => ...` fails with CS0121 (as it did in v8) and needs its parameter types, `(Exception ex, OrderPlaced m) => ...`.

### Middleware and serialization contexts carry the message as `object`

For the same reason, these members are now typed as `object` instead of `Message`. Custom middleware that reads `context.Message.Id`, and code that constructs these types (for example in tests), needs updating:

| Type | Changed members |
| --- | --- |
| `HandleMessageContext` | `Message` property and the constructor's `message` parameter |
| `PublishContext` | `Message` and `Messages` properties, and both constructors |
| `InboundMessage` | `Message` property, the constructor and `Deconstruct` |

In handle middleware, `context.MessageAs<OrderPlaced>()` returns the message typed, or `null` if it's another type. Elsewhere, pattern match as above.

### Other public API changes

- `IMessagePublisher.PublishAsync` and `IMessageBatchPublisher.PublishBatchAsync` are now generic methods (`PublishAsync<TMessage>(TMessage message, ...) where TMessage : class`). Single-message call sites compile unchanged, and NSubstitute assertions such as `Received().PublishAsync(Arg.Any<Message>(), ...)` still match, but hand-written implementations (for example fake publishers in test suites) must implement the generic signatures.
- `WithMiddlewareConfiguration` on `TopicSubscriptionBuilder<T>` and `QueueSubscriptionBuilder<T>` returns the builder itself rather than `ISubscriptionBuilder<T>`, so the subscription can be configured further after it (`t.WithMiddlewareConfiguration(...).WithQueueName("orders")`). Source compatible; recompile code that calls it.
- The `ExactlyOnceMiddleware<T>` constructor has a new `deduplicationKeySelector` parameter (`Func<T, string>`) before `logger`. Prefer `UseExactlyOnce<T>` to constructing it directly.
- Batch publish middleware runs once per message type in the batch. In v8 a batch ran the middleware once, chosen by the type of the first message, with every message in the context. v9 groups a batch by the publication each message resolves to (its runtime type's, or the closest registered base type's) and runs each group through the middleware registered for that publication, with only that group's messages in `PublishContext.Messages`. The groups run concurrently and share the `PublishBatchMetadata` you passed in, so middleware that writes to the metadata for one group affects the others.

### Batch publishing is renamed to `PublishBatchAsync`

**Your v8 batch calls still compile, then fail at runtime.** A `List<T>` is itself a `class`, so `PublishAsync(messages)` now binds to the single-message `PublishAsync<TMessage>` and treats the whole list as one message. No publisher is registered for `List<T>`, so the call throws an `InvalidOperationException` that tells you to call `PublishBatchAsync`. The compiler won't find these call sites for you: search your code for `PublishAsync` calls that pass a collection. Batch publishing has its own method name:

```csharp
// Before
await publisher.PublishAsync(messages, metadata, cancellationToken);

// After
await publisher.PublishBatchAsync(messages, metadata, cancellationToken);
```

Rename batch calls accordingly. Single-message `PublishAsync` call sites are unchanged.

### The default serializer is now System.Text.Json

The default message body serializer changes from **Newtonsoft.Json** to **System.Text.Json** (STJ), which can run under Native AOT. The defaults (`SystemTextJsonMessageBodySerializer.DefaultJsonSerializerOptions`) bind like v8 where STJ allows it: property names are read case-insensitively, public fields are included, get-only collections are populated, and non-ASCII and HTML-sensitive characters aren't escaped. The rest of this section is what still differs.

If you customise the options, start from a copy of the defaults so you keep that behaviour:

```csharp
var options = new JsonSerializerOptions(SystemTextJsonMessageBodySerializer.DefaultJsonSerializerOptions)
{
    // your changes
};

services.AddSingleton<IMessageBodySerializationFactory>(new SystemTextJsonSerializationFactory(options));
```

#### What changes on the wire

Released v8 used Newtonsoft.Json's out-of-the-box settings. By default v9 writes:

- **Enums as strings** (`"Status":"Paid"`) where v8 wrote numbers (`"Status":1`). This applies to the STJ default and to the v9 Newtonsoft opt-in (`new NewtonsoftSerializationFactory()`). Both still read numbers, and v8 reads the strings, so services interoperate. But **SNS filter policies that match an enum's number in the message body stop matching**. Update them before a v9 producer goes live.
- **No `null` properties.** v8 wrote `"Note":null`; v9 leaves the property out (both serializers). Consumers end up with the same value, but a body filter policy that matches `null` changes.
- Whole-number `double` values as `1` rather than `1.0` (STJ only).

For byte-for-byte the v8 wire format, see [Keeping Newtonsoft.Json](#keeping-newtonsoftjson).

#### System.Text.Json vs Newtonsoft.Json checklist

Check each message type for these. None of them fail at startup, and most lose data silently:

- **Newtonsoft attributes are ignored.** A `[Newtonsoft.Json.JsonProperty("customer_id")]` name is lost in both directions: the property is written as `CustomerId`, and `customer_id` from other services isn't read. `[Newtonsoft.Json.JsonConverter]` is ignored too. Use the `System.Text.Json.Serialization` equivalents (`[JsonPropertyName]`, `[JsonConverter]`, `[JsonIgnore]`).
- **A `[Newtonsoft.Json.JsonIgnore]` property is now published.** If you used it to keep data off the wire (a card number, a token, internal notes), switch to `System.Text.Json.Serialization.JsonIgnore` *before* moving to STJ, or that data goes to every subscriber.
- **A property typed as a base class is written as the declared type.** A `Shape Shape` property holding a `Circle` is written with `Shape`'s members only, so `Radius` is dropped. Newtonsoft wrote the runtime type. Use STJ polymorphism (`[JsonDerivedType]`) or a concrete property type. The message itself is unaffected when a publication is registered for its own type, because JustSaying then serializes it by its runtime type (for publications of base types, see below).
- **`object` and `Dictionary<string, object>` values are read as `JsonElement`**, not `long`, `string` or `JObject`, so casts like `(long)extra["retries"]` throw.
- **Reads are strict about types.** STJ throws a `JsonException` (the message goes to redrive and then the error queue) where Newtonsoft converted: quoted numbers (`"Quantity":"5"`), numbers into `string` properties, `"true"` into `bool`, `"NaN"` and `"Infinity"` for `double`, comments and trailing commas. Set `NumberHandling = JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.AllowNamedFloatingPointLiterals` on a copy of the defaults if you need the numeric cases.
- **Publishing `double.NaN` or infinity throws** (`ArgumentException`), where v8 wrote `"NaN"`.
- **Get-only collections are only populated on types with a parameterless constructor.** On a type bound through its constructor (a positional record, for example), give the collection a constructor parameter or a setter.

#### Keeping Newtonsoft.Json

To keep using Newtonsoft.Json, register the factory yourself. `AddJustSaying` registers the System.Text.Json factory with `TryAddSingleton`, so yours wins if you register it with `AddSingleton` (before or after `AddJustSaying`), or with `TryAddSingleton` before it:

```csharp
using JustSaying.Messaging.MessageSerialization;
using Newtonsoft.Json;

// Exactly v8's wire format: enums as numbers, nulls written.
services.AddSingleton<IMessageBodySerializationFactory>(
    new NewtonsoftSerializationFactory(new JsonSerializerSettings()));

services.AddJustSaying(builder => builder.Messaging(c => c.WithRegion("eu-west-1")));
```

`new NewtonsoftSerializationFactory()` with no settings uses v9's defaults instead (enums as strings, nulls left out). If you passed your own `JsonSerializerSettings` in v8, pass the same ones and the wire format doesn't change:

```csharp
services.AddSingleton<IMessageBodySerializationFactory>(
    new NewtonsoftSerializationFactory(new JsonSerializerSettings
    {
        NullValueHandling = NullValueHandling.Ignore,
    }));
```

StructureMap resolves the *last* registration rather than the first, so there register it **after** `AddJustSaying`:

```csharp
var container = new Container(registry =>
{
    registry.AddJustSaying("eu-west-1");
    registry.For<IMessageBodySerializationFactory>()
            .Use(new NewtonsoftSerializationFactory())
            .Singleton();
});
```

Newtonsoft.Json remains fully supported as an opt-in. It is not Native-AOT-compatible, so `NewtonsoftSerializationFactory` is annotated with `[RequiresUnreferencedCode]` / `[RequiresDynamicCode]` and will produce trim/AOT warnings in a project that opts into those analysers.

#### Rolling upgrade of a mixed v8/v9 fleet

v8 and v9 services share topics and queues without problems as long as they agree on the body format. To get from v8 to STJ without a flag day:

1. Upgrade every service to v9 with `new NewtonsoftSerializationFactory(new JsonSerializerSettings())`, or the settings you used in v8. The wire stays byte-identical, so v8 and v9 services can deploy in any order.
2. Once no v8 service is left, prepare the message types using the checklist above. Add the System.Text.Json attributes alongside the Newtonsoft ones (each library ignores the other's) and keep both until every service is on STJ. Change SNS filter policies that match enum numbers or `null` in the body to also match the new values.
3. Switch consumers to STJ by removing the Newtonsoft registration, then switch producers. STJ reads what the Newtonsoft settings write (apart from the strict cases in the checklist), so nothing sends the new format until everything can read it.

### Serialization interface is generic

`IMessageBodySerializer` is now the generic `IMessageBodySerializer<T>` on the public surface (an internal type-erased seam handles the runtime boundary). If you implement a custom serializer or serialization factory, update to the generic signatures. Routing and serialization remain by each message's runtime type, as in v8: a single (or batch) publish of a base-typed instance is still routed to, and serialized by, the publisher registered for its concrete type.

### Publications for base classes and interfaces receive derived messages

In v8 a publication for an abstract class or interface (for example `WithTopic<WarehouseEvent>()`) was never used: publishing a derived message failed with "no publishers registered". v9 falls back to it. When no publication is registered for a message's runtime type, the message goes to the publication for its closest base class, otherwise for an interface it implements (if more than one registered interface matches, publishing throws and names them). A publication for the exact runtime type always wins, so existing registrations behave as before. Batches are grouped by the publication each message resolves to. Subscriptions fall back the same way, so a `ForTopic<WarehouseEvent>()` handler receives the derived messages its serializer returns.

The message is serialized as the registered type. With a `[JsonPolymorphic]` base type and the System.Text.Json serializer, the body carries the type discriminator, so a base-type consumer can deserialize it. Without polymorphism configured, `SystemTextJsonMessageBodySerializer<T>` would write only the members of `T`, so for an abstract class or interface it throws when the bus is built, saying how to configure it. `NewtonsoftMessageBodySerializer<T>` writes the runtime type's members but no discriminator.

### Native AOT setup

JustSaying's own code is trim- and AOT-safe, but the default STJ registration uses reflection, which isn't available under Native AOT. Register a source-generated `JsonSerializerContext` through `SystemTextJsonSerializationFactory`:

```csharp
// Every message type you publish or handle, plus the runtime types of any object-typed values.
[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(OrderPlaced))]
[JsonSerializable(typeof(OrderShipped))]
public sealed partial class MessagesJsonContext : JsonSerializerContext;

// Copy JustSaying's defaults so the AOT build reads and writes like the reflection-based default.
var options = new JsonSerializerOptions(SystemTextJsonMessageBodySerializer.DefaultJsonSerializerOptions)
{
    TypeInfoResolver = MessagesJsonContext.Default,
};

services.AddSingleton<IMessageBodySerializationFactory>(new SystemTextJsonSerializationFactory(options));
```

When reflection-based serialization is off, a message type that's missing from the context (or no context at all, as with the default registration) fails when the bus is built, with an `InvalidOperationException` naming the type, rather than at the first publish or receive.

**`UseStringEnumConverter = true` is required** for wire compatibility. The default writes enums as strings using a converter that needs dynamic code, so under Native AOT it isn't there. Without the setting, an AOT service writes enums as numbers and **can't read the strings** that JIT and v8-style producers send: those messages fail to deserialize and end up in the error queue. JustSaying doesn't check this for you.

To reproduce AOT serializer behaviour without publishing natively, set `<PublishAot>true</PublishAot>` in the project. That turns off reflection-based serialization and dynamic code in `dotnet run` and `dotnet test` too. Building with `-p:JsonSerializerIsReflectionEnabledByDefault=false` turns off only reflection: it shows a type missing from the context, but enums still go out as strings because dynamic code is still available.

Newtonsoft.Json isn't supported under Native AOT.

## Exactly-once handling requires a stable key for non-`Message` payloads

In v8 every message derived from `Message`, so `UseExactlyOnce<TMessage>` always deduplicated on `Message.UniqueKey()`. A message that doesn't derive from `Message` has no such key, so v9 asks you for one:

```csharp
// Message-derived types: unchanged, uses Message.UniqueKey()
pipeline.UseExactlyOnce<OrderAccepted>("orders-handler");

// Non-Message types: provide a stable deduplication key, or registration throws
pipeline.UseExactlyOnce<OrderPlaced>("orders-handler",
    deduplicationKeySelector: m => m.OrderRef);
```

If a non-`Message` type is used without a `deduplicationKeySelector`, `UseExactlyOnce` throws at registration (startup) rather than degrading silently at runtime. A selector that returns null or whitespace for a given message doesn't collapse unrelated messages onto a shared lock key: that message is not handled, an error is logged, and it stays on the queue for its redrive policy.

`UseExactlyOnce<TMessage>` on a subscription whose message type isn't a `TMessage` now throws when the bus is built, rather than failing for every message.

The lock key for a **generic** message type now uses its C# spelling (`myapp.envelope<myapp.orderplaced>`) instead of the CLR name, which embedded the type arguments' assembly versions and so changed — silently disabling deduplication — on every deploy. Keys for non-generic types are unchanged.

## One publication per message type

Registering two publications for the same message type (for example `WithTopic<Order>()` twice, or a
`WithTopic<Order>()` alongside a `WithQueue<Order>()`) previously last-write-wins: the earlier
registration was silently discarded. v9 throws at startup instead:

> A publisher for message type 'Order' is already registered. Each message type can only have one publication.

If you hit this, remove the redundant registration — only one of them was ever taking effect.

## Destinations are values: `TopicDestination` and `QueueDestination`

The fluent registration API is rebuilt around two destination values. A `TopicDestination` or `QueueDestination` says
*which* resource a registration targets and — when JustSaying owns it — *how to create it*; the
registration builders configure publish/read-time behaviour only, and are the same type whether
the resource is created by JustSaying or already exists:

```csharp
p.WithTopic<OrderPlaced>();                                   // by convention, created
p.WithTopic<OrderPlaced>(TopicDestination.Named("orders"));              // by name, created
p.WithTopic<OrderPlaced>(TopicDestination.Named("orders", t => t
    .WithTag("team", "payments")
    .WithEncryption(masterKeyId)));                           // creation config lives on the value
p.WithTopic<OrderPlaced>(TopicDestination.FromArn(topicArn));            // pre-existing, never created —
                                                              // no creation config to mis-set

s.ForQueue<Refund>(QueueDestination.Named("refunds", q => q
    .WithMessageRetention(TimeSpan.FromDays(4))
    .WithNoErrorQueue()));
s.ForQueue<Refund>(QueueDestination.FromUri(queueUri));
s.ForQueue(QueueDestination.FromUri(queueUri), q => q                    // multi-type over an existing queue
    .Handling<OrderPlaced>()
    .HandlingCloudEvent<ParcelShipped>("com.example.parcel-shipped"));

s.ForTopic<OrderPlaced>(cfg => cfg
    .WithQueue(QueueDestination.Named("orders-sub", q => q.WithTag("team", "payments")))
    .WithFilterPolicy(filterPolicyJson)
    .WithSubscriptionGroup("orders"));
```

This restructures the v8 fluent surface:

- **Removed:** `WithWriteConfiguration(...)`, `WithReadConfiguration(...)`, `WithTag(...)` on the
  registration builders, the `SnsWriteConfigurationBuilder`/`SqsWriteConfigurationBuilder`/
  `SqsReadConfigurationBuilder` wrappers and their `SqsConfigurationBuilder<TConfiguration, TBuilder>`
  base class, `QueueAddressConfiguration`, and the `TopicAddressPublicationBuilder`/
  `QueueAddressPublicationBuilder`/`QueueAddressSubscriptionBuilder` classes.
- **Where each knob went:** queue/topic creation settings (retention, visibility timeout,
  delivery delay, error-queue settings, encryption, tags) → `TopicDestination.Named`/`QueueDestination.Named`/
  `*.ByConvention` configuration; publish-time settings → the builder (`WithSubject`,
  `WithCompression`, `WithRawMessages`, `WithExceptionHandler`); subscription settings on
  `ForTopic` → the builder (`WithRawMessageDelivery`, `WithFilterPolicy`,
  `WithTopicSourceAccount`); read-time settings → the builder (`WithSubscriptionGroup`,
  `WithRawMessageDelivery`). The full mapping is in the table below.
- **Kept:** `WithTopicArn<T>`, `WithQueueArn/Url/Uri<T>`, `ForQueueArn/Url/Uri<T>` remain, now
  delegating to the unified methods; their configure lambdas are retyped to the merged builders,
  which carry every member the old address builders had (with `T`-typed delegates, and
  `WithReadConfiguration` on the subscription side replaced by `WithSubscriptionGroup` and
  `WithRawMessageDelivery`).
- **Now works everywhere:** publish exception handlers apply to created topics too (previously
  the fluent create path silently dropped them), and compression consistently falls back to the
  bus-wide default options in every mode.

The CloudEvents registrations take the same values, so they never need per-address variants:

```csharp
p.WithCloudEventTopic<ParcelShipped>(TopicDestination.FromArn(topicArn),
    "com.example.parcel-shipped", source);
p.WithCloudEventQueue<OrderCancelled>(QueueDestination.FromUrl(queueUrl),
    "com.example.order-cancelled", source);
s.ForCloudEventTopic<ParcelShipped>(TopicDestination.Named("parcels"), "com.example.parcel-shipped");
s.ForCloudEventQueueData<OrderCancelled>(QueueDestination.FromUrl(queueUrl), "com.example.order-cancelled");
```

### Porting v8 configuration, setting by setting

In v8, queue and topic creation settings were configured on the registration builders through
`WithWriteConfiguration`, `WithReadConfiguration` and `WithTag`. Those are gone, so every v8 call
site that used one of them, or an explicitly `Message`-typed delegate, needs a source change. Call
sites that only name a queue or topic, address an existing one by ARN or URL, or set a subject,
compression or middleware, mostly compile unchanged. (A review of 27 representative v8 call sites
found 11 that no longer compile.) Each setting moves as follows, where `t` is the configuration
of a `TopicDestination` and `q` of a `QueueDestination` (`Named(name, x => ...)` or
`ByConvention(x => ...)`), and `c` is the registration builder.

**Topic publications** (`WithTopic<T>(c => ...)`):

| v8 | v9 |
| --- | --- |
| `c.WithTag(key, value)` (tags the topic) | `t.WithTag(key, value)` |
| `c.WithWriteConfiguration(w => w.Encryption = sse)` | `t.WithEncryption(sse)` (or `t.WithEncryption(kmsMasterKeyId)`) |
| `w.Subject = subject` | `c.WithSubject(subject)` |
| `w.CompressionOptions = options` | `c.WithCompression(options)` |
| `w.HandleException = handler`, `SnsWriteConfigurationBuilder.WithErrorHandler(handler)` | `c.WithExceptionHandler(handler)`, now typed `Func<Exception, T, bool>` |
| `w.IsRawMessage = true` | Removed: it never changed what was published to a topic. Raw delivery is a subscription setting, `ForTopic<T>(c => c.WithRawMessageDelivery())`. |
| `c.WithTopicName(name)` | Unchanged, or `WithTopic<T>(TopicDestination.Named(name))` |
| `c.WithTopicName(Func<Message, string>)` | `c.WithTopicName(Func<T, string>)` |
| `WithTopicArn<T>(arn, c => ...)` with a `TopicAddressPublicationBuilder<T>` | Unchanged, but `c` is a `TopicPublicationBuilder<T>` with `T`-typed delegates; or `WithTopic<T>(TopicDestination.FromArn(arn), c => ...)` |

**Queue publications** (`WithQueue<T>(c => c.WithWriteConfiguration(w => ...))`), and the queue
settings of **subscriptions** (`ForQueue<T>(c => c.WithReadConfiguration(r => ...))` and
`ForTopic<T>(c => c.WithReadConfiguration(r => ...))`). Pass the destination as
`WithQueue<T>(destination, c => ...)`, `ForQueue<T>(destination, c => ...)` or
`ForTopic<T>(c => c.WithQueue(destination))`:

| v8 (`w`/`r` is the `SqsWriteConfiguration`/`SqsReadConfiguration`, or the builder method) | v9 |
| --- | --- |
| `QueueName`, `WithQueueName(name)` | `QueueDestination.Named(name)`, or `c.WithQueueName(name)` |
| `MessageRetention`, `WithMessageRetention(value)` | `q.WithMessageRetention(value)` |
| `VisibilityTimeout`, `WithVisibilityTimeout(value)` | `q.WithVisibilityTimeout(value)` |
| `DeliveryDelay` | `q.WithDeliveryDelay(value)` |
| `RetryCountBeforeSendingToErrorQueue` | `q.WithRetriesBeforeErrorQueue(value)` |
| `ErrorQueueRetentionPeriod` | `q.WithErrorQueueRetention(value)` |
| `ErrorQueueOptOut = true`, `WithNoErrorQueue()`, `WithErrorQueueOptOut(true)` | `q.WithNoErrorQueue()` |
| `ErrorQueueOptOut = false`, `WithErrorQueue()`, `WithErrorQueueOptOut(false)` | Nothing: an error queue is the default |
| `ServerSideEncryption`, `WithEncryption(...)` | `q.WithEncryption(...)` |
| `w.IsRawMessage = true` (queue publication) | `c.WithRawMessages()` |
| `w.CompressionOptions` (queue publication) | `c.WithCompression(options)` |
| `c.WithTag(key, value)` on `ForQueue<T>` **and on `ForTopic<T>`**, `r.Tags` | `q.WithTag(key, value)`. On `ForTopic` the v8 tag went on the subscription's *queue* (and its error queue), never on the topic, and it still does. |

**Subscription settings** (`ForQueue<T>`, `ForTopic<T>`):

| v8 | v9 |
| --- | --- |
| `r.SubscriptionGroupName`, `WithSubscriptionGroup(name)` | `c.WithSubscriptionGroup(name)` |
| `r.TopicSourceAccount`, `WithTopicSourceAccount(id)` | `c.WithTopicSourceAccount(id)` |
| `r.FilterPolicy` | `c.WithFilterPolicy(json)` |
| `r.RawMessageDelivery = true` | `c.WithRawMessageDelivery()` |
| `r.TopicName` | `c.WithTopicName(name)`, or `ForTopic<T>(TopicDestination.Named(name), c => ...)` |
| `r.PublishEndpoint` | Removed: it is always the topic name. |
| `ForQueueUrl/Arn/Uri<T>(..., c => c.WithReadConfiguration(r => ...))` with a `QueueAddressConfiguration`: `r.SubscriptionGroupName`, `r.RawMessageDelivery` | `c.WithSubscriptionGroup(name)`, `c.WithRawMessageDelivery()` |

`ForTopic<T>` subscribes to a topic by name (in another account with `WithTopicSourceAccount`); it
doesn't accept `TopicDestination.FromArn`.

> **Port every `WithReadConfiguration` setting; don't delete the call.** A subscription converges
> its queue on every start to the settings its destination declares, and to the *defaults* for the
> rest (see below). Deleting a v8 `WithReadConfiguration(...)` call instead of porting it resets
> the live queue on the next deploy: the visibility timeout goes back to 30 seconds, retention to 4
> days, delivery delay to 0 and the retries before the error queue to 5, and a queue that opted out
> of an error queue gets a new `_error` queue and a redrive policy. (Encryption and tags are the
> exception: they are never removed.)

### What JustSaying does to an owned queue on startup

A `QueueDestination` gives the same queue whether a publication or a subscription creates it: the
same attributes, the same `_error` queue and redrive policy, and the same tags on both queues.
`WithEncryption` now covers the `_error` queue too, which is created with (and updated to) the main
queue's KMS settings; v8 left the error queue unencrypted. The
creation settings are validated when the bus is built, for publications as well as subscriptions
(v8 never validated a publication's queue settings).

v9 also checks names and values that v8 passed through to AWS, so they fail when the destination
value is created or the bus is built, naming the registration, instead of as an AWS error on startup:

- Queue and topic names: only `A-Z a-z 0-9 - _`, at most 256 characters for a topic and 80 for a
  queue *including* the `_error` suffix of its error queue (so at most 74 unless it opts out of an
  error queue). A blank or whitespace name passed to `Named` throws instead of silently falling
  back to the naming convention. The default naming convention can produce a 75 to 80 character
  queue name from a long message type name, leaving its `_error` queue's name too long for SQS;
  give the queue a shorter name (`QueueDestination.Named(...)` or `WithQueueName(...)`) or opt out
  of the error queue (`WithNoErrorQueue()`), as the error says. The convention itself is unchanged,
  so existing queues keep their names.
- `.fifo` names throw "FIFO queues are not supported" / "FIFO topics are not supported". JustSaying
  never set a `MessageGroupId`, so publishing to a FIFO queue or topic always failed.
- The visibility timeout must be more than zero and at most 12 hours, and the retries before the
  error queue between 1 and 1000 (unless the queue has no error queue). `WithNoErrorQueue()`
  combined with `WithRetriesBeforeErrorQueue(...)` or `WithErrorQueueRetention(...)` throws, as
  they configure the error queue it opts out of.
- `WithEncryption` on a queue or topic throws for a `null` (`ArgumentNullException`) or blank
  (`ArgumentException`) KMS key id, rather than failing as an AWS error on startup. That includes
  a `ServerSideEncryption` whose `KmsMasterKeyId` is blank, which `SqsBasicConfiguration.Validate()`
  rejects too.
- Queue URLs (`QueueDestination.FromUrl`/`FromUri`, `ForQueueUrl`, `WithQueueUrl`) must have an
  absolute URL (a relative `Uri` throws `ArgumentException`) with an `{account}/{queue}` path, and
  a `regionName` that contradicts the region in the URL throws. `WithQueueUrl<T>`/`WithQueueUri<T>`
  take a `regionName`, as `ForQueueUrl<T>`/`ForQueueUri<T>` do, for a URL that doesn't say its region
  (such as a local emulator's).
  VPC-endpoint, FIPS and legacy (`{region}.queue.amazonaws.com`, `queue.amazonaws.com`) URLs are
  now accepted; v8 rejected them unless a `regionName` was passed. Topic and queue ARNs must include
  the region and account, and `TopicDestination.FromArn` rejects a subscription ARN.

On every start, an owned queue that already exists is updated:

- **A subscription** converges the queue to its destination value: every setting it declares, and
  the default for every setting it doesn't (v8 parity).
- **A publication** converges only the settings its destination declares, and leaves the rest as
  they are. A point-to-point queue is usually shared with a subscriber in another service, which owns
  the rest, so `WithQueue<T>()` or `QueueDestination.Named(q)` never resets that subscriber's
  visibility timeout or adds an error queue it opted out of. (v8 only created a publication's queue
  and never updated it.)

Some things are never undone implicitly, by either kind of registration:

- **Encryption is never removed.** A destination without `WithEncryption` leaves an existing
  queue's (or topic's) KMS settings as they are; one with `WithEncryption` adds or changes them. v8
  *removed* the encryption from a subscription's queue whose configuration didn't mention it, so
  deleting a v8 `WithReadConfiguration(c => c.WithEncryption(...))` call would silently decrypt the
  queue. To decrypt a queue on purpose, change it outside JustSaying.
- **Tags are only added.** A tag removed from the destination stays on the queue or topic.
- **`WithNoErrorQueue()` doesn't remove an existing error queue.** It stops JustSaying creating one;
  an existing `RedrivePolicy` and `_error` queue are left in place.

And one thing is always overwritten (v8 parity): when a topic subscription subscribes its queue to
the topic, it rewrites the queue's access `Policy` with a statement allowing that topic to send to
it, replacing any statements added outside JustSaying.

A publication and a subscription in the same app that declare *different* settings for the same
queue each apply their own on startup, so the last one to start wins. Declare the settings once and
share the `QueueDestination` value between them.

## CloudEvents (new package: `JustSaying.CloudEvents`)

v9 can publish and consume [CloudEvents 1.0](https://github.com/cloudevents/spec) structured-mode envelopes via the new `JustSaying.CloudEvents` package. The envelope is chosen **per registration**, not per application: `services.AddJustSayingCloudEvents(...)` registers the CloudEvents serializer as its own service and leaves the app-wide default serializer untouched, so legacy, plain-JSON and CloudEvents registrations coexist in one app.

```csharp
services.AddJustSayingCloudEvents();

// publications — only the CloudEvents registration writes CloudEvents
p.WithTopic<OrderPlaced>();                                       // legacy (Message-derived)
p.WithTopic<PaymentTaken>();                                      // plain JSON POCO
p.WithCloudEventTopic<ParcelShipped>("com.example.parcel-shipped",
    source: new Uri("/parcels", UriKind.Relative));               // CloudEvents

// point-to-point queue publications have a matching registration; the CloudEvents
// serializer is self-describing, so the envelope goes to the queue verbatim
// (no { "Subject", "Message" } wrapper)
p.WithCloudEventQueue<OrderCancelled>("com.example.order-cancelled",
    source: new Uri("/orders", UriKind.Relative));

// topic subscriptions — the topic and queue are named after T, like WithCloudEventTopic<T>
s.ForCloudEventTopic<ParcelShipped>("com.example.parcel-shipped");      // handler receives CloudEvent<T>
s.ForCloudEventTopicData<RefundIssued>("com.example.refund-issued");    // handler receives bare T

// point-to-point queue subscriptions, the counterpart of WithCloudEventQueue<T>
s.ForCloudEventQueue<OrderCancelled>("com.example.order-cancelled");    // handler receives CloudEvent<T>
s.ForCloudEventQueueData<RefundIssued>("com.example.refund-issued");    // handler receives bare T

// queue subscriptions — one queue can mix native and CloudEvents messages
s.ForQueue("orders", q => q
    .Handling<LegacyOrderPlaced>()                                // native, routed by Subject
    .HandlingCloudEvent<ParcelShipped>("com.example.parcel-shipped")   // handler receives CloudEvent<T>
    .HandlingCloudEventData<OrderCancelled>("com.example.order-cancelled")); // handler receives bare T
```

The `type` argument can be left out of `WithCloudEventTopic/Queue<T>` and `ForCloudEventTopic/Queue[Data]<T>`; the registration then uses the type mapped with `CloudEventOptions.MapType<T>(...)`, and fails when the bus is built, naming the registration, if `T` has none. Each also takes a `TopicDestination`/`QueueDestination` in place of the name convention.

Use a **relative** `source` (`/parcels`) unless every consumer accepts an absolute URI: AWS.Messaging, for one, rejects an absolute `source`. The value is written exactly as given.

`WithCloudEventTopic<T>`/`WithCloudEventQueue<T>` accept both a bare `T` (the envelope's `id`, `time` and `source` are defaulted) and a `CloudEvent<T>` (to set `source`, `subject`, `dataschema` and extension attributes per message). Their optional `configure` callback is the usual `TopicPublicationBuilder<T>`/`QueuePublicationBuilder<T>`, applied to both shapes (an exception handler or topic-name customizer receives the payload, `CloudEvent<T>.Data`). A minted `id`/`time` is fixed per message instance, so publish retries don't change it.

For an all-CloudEvents application, opt the CloudEvents serializer in as the app-wide default — then plain `WithTopic<T>`/`ForQueue<T>` registrations speak CloudEvents too, and every published type must have a `type` mapped in `CloudEventOptions` (an unmapped type fails at startup):

```csharp
services.AddJustSayingCloudEvents(options =>
{
    options.Source = new Uri("/orders", UriKind.Relative);
    options.MapType<OrderPlaced>("com.example.order-placed");
    options.UseAsDefault = true;
});
```

`Source` is only needed to publish: a consume-only app can leave it unset, and an app that publishes without one fails at its first publish. A plain registration of the envelope itself (`ForTopic<CloudEvent<T>>`, `WithTopic<CloudEvent<T>>`) isn't supported by the app-wide default and fails at startup; use `ForCloudEventTopic<T>`, `HandlingCloudEvent<T>` or `WithCloudEventTopic<T>`.

`AddJustSayingCloudEvents` can be called more than once (for example by a library that maps its own types): each call's delegate configures the same `CloudEventOptions`, in call order. A later call can turn `UseAsDefault` on, but not off again.

The `data` payload is serialized with the app's own `IMessageBodySerializationFactory` (whatever `AddJustSaying` uses for its other messages), so a source-generated `JsonSerializerContext` registered once for Native AOT covers CloudEvents data too, and the data's JSON matches the rest of the app. Set `CloudEventOptions.DataSerializationFactory` to use a different one.

With `UseAsDefault = true`, **registration order matters**: `AddJustSayingCloudEvents` replaces the `IMessageBodySerializationFactory` registration and captures the one registered before it as the data serializer. Register a custom factory (a source-generated `SystemTextJsonSerializationFactory` for Native AOT, or `NewtonsoftSerializationFactory`) *before* `AddJustSayingCloudEvents`, or set `CloudEventOptions.DataSerializationFactory`. A `services.AddSingleton<IMessageBodySerializationFactory>(...)` added *after* it overrides the CloudEvents factory and silently disables `UseAsDefault`. `AddJustSaying`'s own default composes in either order.

Single-type subscriptions can also override their serializer per registration via `WithMessageBodySerializer(IMessageBodySerializer<T>)`, now available on the `ForTopic<T>`/`ForQueue<T>` builders as well as `ForQueueUrl<T>`/`ForQueueArn<T>`.

### What is supported

- **JSON escaping.** The envelope is written with relaxed escaping, like JustSaying's default serializer: `application/cloudevents+json`, non-ASCII and HTML-sensitive characters are written as-is, in `data` too.
- **Structured mode only.** The whole event is the message body (`application/cloudevents+json`); binary mode (attributes as SNS/SQS message attributes) is neither written nor read.
- **No batch format.** A JSON array of events (`application/cloudevents-batch+json`) is not supported; publish and consume one event per message.
- **Third-party consumers of a topic** should subscribe with SNS `RawMessageDelivery` enabled, so they receive the CloudEvent itself rather than the SNS notification wrapping it. JustSaying subscribers read either.
- **Data.** JSON `data` is read inline, and JSON sent as `data_base64` is decoded and read the same way. The `datacontenttype` is checked for both: absent means JSON, and any non-JSON media type fails handling, even with inline `data`. On publish, `CloudEvent<T>` rejects a `dataContentType` that isn't a JSON media type. Other media types, an event with both members, and a data-less event (`data` absent or `null`) fail handling — they are retried and then dead-lettered, never handed to a handler with no payload.
- **Validation on read.** An event must have `specversion` `1.0`, non-empty `id` and `type`, and a `source` that is a URI-reference; `time`, when present, must be RFC 3339 with an offset (a leap second, `23:59:60`, is rejected, as the CloudEvents SDK for .NET does). A registration whose `type` is known reads only events of that `type`. This applies alike to registrations that hand the handler a `CloudEvent<T>` and to those that hand it the bare `T`. An invalid event fails handling (retried, then dead-lettered) rather than reaching a handler half-populated.
- **Extensions** must be named with lowercase letters and digits only (`tenantid`, not `TenantId` or `tenant-id`), and have a non-null value (leave an unset attribute out); `CloudEvent<T>` rejects anything else, and keeps a read-only copy of the extensions it was given. An inbound integer or boolean extension is kept as its JSON text (`"42"`, `"true"`).

### Exactly-once on the CloudEvents id

`CloudEvent<T>` isn't a `Message`, so `UseExactlyOnce` needs a key selector. Key it on the event `id`, which a producer keeps across its own retries:

```csharp
s.ForCloudEventTopic<ParcelShipped>("com.example.parcel-shipped", t => t
    .WithMiddlewareConfiguration(m => m
        .UseExactlyOnce<CloudEvent<ParcelShipped>>("parcel-handler", deduplicationKeySelector: e => e.Id)
        .UseDefaults<CloudEvent<ParcelShipped>>(typeof(ParcelShippedHandler))));
```

### Moving a type from native JustSaying to CloudEvents

A consumer can accept both shapes of a type on one queue while its producer moves from `WithTopic<T>` to `WithCloudEventTopic<T>`:

```csharp
s.ForQueue("parcels", q => q
    .Handling<ParcelShipped>()                                          // the native publications
    .HandlingCloudEventData<ParcelShipped>("com.example.parcel-shipped")); // the CloudEvents ones
```

Both reach the same `IHandlerAsync<ParcelShipped>`. Registration order doesn't matter: on a multi-type queue the discriminators run in a fixed order — any added with `WithDiscriminator`, then the CloudEvents `type`, and the SNS `Subject` last — and the first to recognise a message decides its type. A CloudEvents publication also carries the payload's type name as its SNS `Subject`, but a CloudEvent is always routed by its `type`; one whose `type` isn't registered on the queue is unroutable rather than read as the native type.

Both registrations share one handler pipeline, since a queue has one per message type. To customise it, call `WithMiddlewareConfiguration` on one of them; it then applies to both shapes. Configuring a different one on each throws when the bus is built.


## A subscription's middleware configuration must add the handler

`WithMiddlewareConfiguration` replaces the default pipeline, so it has to add the handler itself with `UseDefaults<T>(handlerType)` or `UseHandler`. In v8 a configuration that didn't (for example one that only called `UseExactlyOnce`) built a pipeline that never ran the handler, and nothing was logged. v9 throws when the bus is built, naming the message type:

```csharp
c.WithMiddlewareConfiguration(m =>
    m.UseExactlyOnce<OrderAccepted>("orders-handler")
     .UseDefaults<OrderAccepted>(typeof(OrderAcceptedHandler)));
```

## Publish re-attempts skip failures that can't succeed

`PublishFailureReAttempts` used to retry every publish failure. v9 fails on the first attempt, with the original exception, when retrying can't help:

- serialization failures (`System.Text.Json.JsonException`, `Newtonsoft.Json.JsonException`, `NotSupportedException` and `ArgumentException`, for example a type missing from a source-generated context or a `double.NaN`);
- a message that is too large for its destination (`MessageTooLargeException`, see below);
- an `OperationCanceledException` after the caller's cancellation token was cancelled.

AWS and network failures are retried as before. This applies to single and batch publishing.

## Message size limits belong to the destination

v8 compression assumed that SNS and SQS both had a fixed 256 KB limit. SQS queues now accept 1 MiB by default, and SNS topics accept up to 1 MiB if their `MaximumMessageSize` attribute is raised, so v9 takes the limit from the destination: 256 KiB for a topic and 1 MiB for a queue, unless configured otherwise.

- **Tell JustSaying about a limit that was changed outside it.** By default JustSaying doesn't read the attribute, so it would reject messages that a raised topic accepts. For a topic JustSaying owns, use `TopicDestination.Named(name, t => t.WithMaximumMessageSize(bytes))`, which also applies the limit to the topic on startup. For a topic addressed by ARN use `c.WithMaximumMessageSize(bytes)`, which only describes it. Use the same method on a queue publication for a queue with a limit *below* 1 MiB, such as one created by tooling that defaults to 256 KiB; without it, messages between the two are no longer compressed and SQS rejects them.
- **Or have JustSaying read the limit.** `WithMaximumMessageSizeFromTopic()`, for a topic addressed by ARN, and `WithMaximumMessageSizeFromQueue()`, for any queue, read the attribute on startup. They require the `sns:GetTopicAttributes` and `sqs:GetQueueAttributes` permissions, and startup fails if the attribute can't be read.
- **`PublishCompressionOptions.MessageLengthThreshold` is now `int?`** and defaults to `null`, meaning 2 KiB below the destination's limit: 254 KiB for a default topic, as before, but 1,022 KiB for a queue. Set it explicitly to keep compressing smaller messages sent to queues. It no longer has to account for the limit, because a message that doesn't fit is compressed whatever the threshold.
- **A compressed body is only used if it's smaller** than the original, including the `Content-Encoding` attribute. v8 always used it.
- **A message that still doesn't fit throws `MessageTooLargeException`** (a `PublishException`) before anything is sent. v8 sent it, and AWS rejected it. As with a serialization failure, it isn't passed to `WithExceptionHandler`.
- **Batches are split by combined size as well as by count.** AWS limits the size of the whole request, so v8 batches of messages that were each small enough could be rejected.
- **Every message in a batch is converted before the first request is sent**, so one that can't be serialized or is too large fails the batch before any of that publication's messages are published. Each request is then retried on its own.

## Message identity and naming

A message that doesn't derive from `Message` has no id JustSaying can read, so publish and handle logs show its id as `(null)` and the publish activity has no `messaging.message.id` tag. Message naming is unchanged: the SNS `Subject` is still the unqualified type name, customisable through `IMessageSubjectProvider` as in v8.

## Multi-type queues

A single queue can now carry more than one message type. Register every type the queue carries on one subscription, and each inbound message is dispatched to the handler for its own type, resolved from a discriminator on the wire (the SNS `Subject` by default):

```csharp
s.ForQueue("orders", q => q
    .Handling<OrderPlaced>()
    .Handling<OrderCancelled>());
```

A message that no registered type matches (for example a type the producer ships before this consumer handles it, or a mistyped subject) is **not deleted**. It is logged at Error, naming the message id, the queue, what each discriminator found (e.g. `subject 'OrderRefunded'`) and the registered type names, and left on the queue, so the redrive policy moves it to the error queue once its retries are used up. Redrive it from there when a consumer can handle it.

Raw message delivery strips the SNS envelope, and with it the `Subject`. A multi-type subscription that uses raw delivery and routes only by `Subject` (the default) can never route a message, so it now fails when the bus is built; add a discriminator that reads the type from the body or attributes (such as `CloudEventTypeDiscriminator`) or turn raw delivery off.

A multi-type queue can be subscribed to SNS topics. As with `ForTopic<T>()`, on startup each topic is created if it doesn't exist, the queue is subscribed to it, and the queue's policy allows the topic to send to it. `SubscribeToTopic<T>()` subscribes to the topic the naming convention names after `T` (the one `ForTopic<T>()` subscribes to); `SubscribeToTopic(TopicDestination.Named("..."))` subscribes to a topic by name. Both take an optional SNS filter policy, and use raw delivery when `WithRawMessageDelivery()` is called:

```csharp
s.ForQueue("orders", q => q
    .Handling<OrderPlaced>()
    .Handling<OrderCancelled>()
    .SubscribeToTopic<OrderPlaced>()
    .SubscribeToTopic(TopicDestination.Named("cancellations"), """{ "region": ["eu"] }"""));
```

The queue is created (or updated) once on startup, however many topics it's subscribed to. A topic owned by another AWS account is subscribed to by its account id, as `ForTopic<T>(t => t.WithTopicSourceAccount(...))` does; the callback overloads also take the filter policy:

```csharp
s.ForQueue("orders", q => q
    .Handling<OrderPlaced>()
    .SubscribeToTopic<OrderPlaced>(t => t
        .WithTopicSourceAccount("111122223333")
        .WithFilterPolicy(policy)));
```

A multi-type queue addressed by URL or ARN can't be subscribed to topics (JustSaying never changes a queue it doesn't own), but it can use `WithQueueExistenceCheck()`, as a single-type one can.

**Breaking:** a queue can no longer be subscribed to more than once with different types. In v8, `ForQueue<A>()` and `ForQueue<B>()` (or `ForTopic<A>()` and `ForTopic<B>()`) on the same queue name started up fine, but the two subscriptions competed for the queue's messages, so each received some of the other's and deserialized them as the wrong type, with default field values and no error. v9 fails when the bus is built, naming the queue and both types; subscribe once with a multi-type subscription instead, as above, which the error spells out. For two `ForTopic` registrations sharing a queue:

```csharp
// v8
s.ForTopic<OrderPlaced>(t => t.WithQueueName("orders"));
s.ForTopic<OrderCancelled>(t => t.WithQueueName("orders").WithFilterPolicy(policy));

// v9
s.ForQueue("orders", q => q
    .Handling<OrderPlaced>()
    .Handling<OrderCancelled>()
    .SubscribeToTopic<OrderPlaced>()
    .SubscribeToTopic<OrderCancelled>(policy));
```

A queue is recognised however it's given: by name, or by a URL or ARN of a queue with that name in the same region (a URL that doesn't say its region, such as a local emulator's, is taken to be in the bus region). Subscribing one queue to several topics with the *same* message type is still allowed; registering the same subscription twice (for example `ForTopic<A>()` twice) now fails, as it could handle each message twice.

## Subscription groups size their own buffers and renew visibility

A subscription group used to hold up to `MultiplexerCapacity` (100) plus `BufferSize` (10) per queue messages ahead of its handlers. Under a backlog with slow handlers, those messages could wait out their visibility timeout in memory: SQS delivered them again, so they were handled twice, their deletes silently did nothing, and they moved towards the error queue even though they had been handled.

In v9 a group receives only as many messages as its handlers can start on soon, sized from how long handlers take, and it renews the visibility of the messages it holds while they wait and while they are handled.

* **`WithBufferSize`, `WithMultiplexerCapacity`, `WithDefaultBufferSize` and `WithDefaultMultiplexerCapacity` are obsolete** and have no effect. Remove them.
* **Visibility renewal is on by default.** A handler that runs longer than the queue's visibility timeout keeps its message, up to `WithMaxVisibilityRenewal` (15 minutes by default) from when it was received. Turn it off with `WithVisibilityRenewal(false)` or `WithDefaultVisibilityRenewal(false)`. Renewal only applies to queues subscribed to by name; JustSaying doesn't know the visibility timeout of a queue given by URL or ARN.
* **Receive calls may ask for fewer than `Prefetch` messages** when the group is nearly full.
* **When a group stops,** messages it received but hadn't started handling are made visible again at once, rather than when their lease runs out.
* **`ISqsQueue` has a new member, `ChangeMessageVisibilityBatchAsync`.** Implementations outside JustSaying need to add it.
* New metrics show how long messages wait and whether any leases were lost. See [OpenTelemetry](https://justeattakeaway.github.io/JustSaying/messaging-configuration/opentelemetry#subscription-group-metrics).

## Describing a custom serializer's format

A custom `IMessageBodySerializer<T>` can also describe the format it writes to tooling such as AsyncAPI generation (`JustSaying.AsyncApi`) by implementing **`IMessageBodyFormat`** (its content type), or **`ISystemTextJsonMessageBodySerializer`** when it serializes with System.Text.Json, so that payload schemas can be derived from its options. A serializer that wraps another can implement the same interface and forward it. Serializers that implement neither are documented without a payload schema.
