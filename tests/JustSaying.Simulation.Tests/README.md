# JustSaying.Simulation.Tests

Runs subscriber workloads against InMemoryAws in **virtual time**. Every clock is the same `SimulatedTimeProvider`: SQS visibility timeouts and long polls, JustSaying's own waits, and the simulated handlers. So a scenario such as "400 messages, 3 second handlers, 30 second visibility timeout" plays out five minutes of queue behaviour in under a second.

## How it works

- **`SimulatedTimeProvider`** is a virtual clock. Unlike `FakeTimeProvider`, it can report when the next timer is due.
- **`VirtualTimeDriver`** repeats one loop:
  1. Wait until the thread pool is idle.
  2. Advance the clock to the next timer, never more than 100 ms at once.

  JustSaying awaits with `ConfigureAwait(false)`, so a run can't be fully deterministic. In practice the outcomes repeat: across 20 back-to-back runs, every correctness count was identical, and drain times differed by under a second.
- **`SimulationRunner`** builds one or more buses with `AddJustSaying` and the internal `MessagingBusBuilder.WithTimeProvider`, seeds the backlog straight into SQS, and drives the clock until the queues are empty.
- **`RecordingSqsProxy`** wraps each bus's SQS client to record every receive (with receipt handle and receive count) and every delete. The results are computed from these records:
  - duplicate handler runs
  - redeliveries
  - leases that lapsed before or during handling
  - deletes that used a superseded receipt handle (SQS reports success but deletes nothing)
  - calls to renew visibility
  - messages dead-lettered after being handled
  - how long messages waited before a handler started

## Writing a scenario

```csharp
var result = await SimulationRunner.RunAsync(Scenarios.SingleQueueBacklog with
{
    ConcurrencyLimit = 16,
    ConfigureGroup = g => g.WithVisibilityRenewal(false),
});

result.DuplicateInvocations.ShouldBe(0);
```

Assert outcomes and bounds, not exact event counts. Tests in this project run one at a time, because the driver judges the thread pool to be idle and parallel tests would keep it busy.

## Adding clock-dependent code to JustSaying

`src/JustSaying/BannedSymbols.txt` bans the real-clock APIs:

- `Task.Delay`
- `Stopwatch`
- timed `CancellationTokenSource`
- `Timer`
- `DateTime.UtcNow`

Use the injected `TimeProvider` instead, via `TimeProviderExtensions.DelayAsync` / `CreateTimeoutSource`, `TimeProvider.GetTimestamp` / `GetElapsedTime`, or `TimeProvider.CreateTimer`. Code that reads the real clock would stall or race in these simulations.
