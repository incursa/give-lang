# Synchronous collection map

[CollectionExecution.Map](../Runtime/CollectionExecution.cs) applies an independent function to a fixed, indexable collection. The caller receives a new array in input order.

```csharp
using Monad.Runtime;

using var budget = CpuExecution.Limit(4);
int[] sizes = [9, 2, 5];
long[] squares = CollectionExecution.Map(sizes, n => (long)n * n, workers: 3);
// [81, 4, 25]
```

Keep the collection stable and safe for concurrent reads. Map borrows the elements for the duration of the call and stores returned references directly. It makes no snapshots of mutable objects. Calls may start and finish in any order. Use a separate commit step for ordered effects.

## Scheduling and completion

- `workers` accepts 1–256 including the caller. The caller reserves index zero. Helpers and the caller claim subsequent indices dynamically. The result needs one slot per item. Scheduling needs at most `min(workers, items.Count) - 1` helper tasks.
- Helpers share [CpuExecution](../Runtime/CpuExecution.cs) permits with CPU pairs and stream operations. A budget of four provides three spare permits to all related calls together. Each external caller still participates, so four callers sharing this budget can have up to seven executing lanes. Scopes with different budgets do not share permits.
- Claims never wait for capacity. With no spare permit the caller runs inline. Nested synchronous maps and CPU pairs also run inline. The nesting marker is thread-local. The callback must finish its work synchronously. A returned Task would be an ordinary result element and its asynchronous work would escape this budget.
- Passing a canceled token prevents work, including on an empty input. The map checks for cancellation between items and after reading each index. A callback racing the final check can still run. Capture the token inside long callbacks for cooperative cancellation. The map waits for every admitted callback before returning or throwing, so a callback that never finishes can prevent completion.
- On failure the map stops admitting work as workers observe the fault. It preserves the original exception at the lowest index among observed faults. Which indices start can vary with scheduling. Cancellation acknowledged with the requested token yields to an actual fault. No partial array is published. Completed effects are permanent.

This is a host API. Future compiler lowering must establish independent element evaluation and compatible failure semantics. It would also need to choose a useful work size. Tiny operations may cost less to run with one worker.

## Run the checks

From the repository root with .NET 10, run

```sh
dotnet build -c Release -m:2 Experiments/CollectionChecks
dotnet Experiments/CollectionChecks/bin/Release/net10.0/CollectionChecks.dll
```

The checks hold the caller on index zero while a helper consumes 4,096 other items, then verify stable order and exactly-once evaluation. They exercise 64 maps across four callers sharing two spare permits, saturated fallback, nested pairs and maps, simultaneous faults, cancellation during indexed access and a late fault during cancellation. Separate gated checks hold a callback across failure and cancellation and verify that both callbacks finish before the caller observes the outcome. Ten-second deadlines detect stalls. A 50 ms observation window checks for premature return while the helper is held. These tests sample schedules and do not prove correctness for every interleaving.
