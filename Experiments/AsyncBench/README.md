# Async C# and MonadSharp quotes

This benchmark calls the same generated `Acme.Quotes` methods as the [interop example](../ClrInterop/README.md). It compares them with direct C# implementations in [Workloads.cs](Workloads.cs). Both receive the same [System.Text.Json parser](../ClrInterop/Consumer/RateJson.cs) and the same in-memory supplier. No HTTP requests, package downloads or external services are needed.

From the repository root, use a .NET 10 SDK and a POSIX shell.

```sh
sh Experiments/AsyncBench/run.sh --check
sh Experiments/AsyncBench/run.sh
```

The first command checks correctness and exercises both providers. The second also runs the measurements. Redirect stdout to save the environment and tables. Build logs go to stderr. The script builds [Quotes.msproj.json](../ClrInterop/Quotes/Quotes.msproj.json) in Release, references `Quotes.dll` and `Monad.Runtime.dll` by file path, and removes the temporary build directory on exit.

## Five paths

The supplier returns a rate of 13 for 10 units and 11 for 20 units. Each row in the following table describes one top-level call.

| Path | Export | Reads | JSON parses | Expected result |
| --- | --- | ---: | ---: | ---: |
| Skipped | `Price(4, …)` | 0 | 0 | 48 |
| Single | `Price(10, …)` | 1 | 1 | 140 |
| Shared | `Shared(10, …)` | 1 | 2 | 294 |
| Parallel | `Pair(10, 20, …)` | 2 | 2 | 24 |
| Serial | `SerialPair(10, 20, …)` | 2 | 2 | 24 |

The shared case reuses one response for two orders. The parallel pair starts both reads before either has to finish. The serial pair waits for the first parse to succeed before starting the second read.

[Checks.cs](Checks.cs) holds responses behind explicit completion signals, checks admission and callback counts, and verifies that malformed first JSON prevents the second serial read. The timeout is a stall watchdog. Correctness does not depend on the speed of the machine.

## Measurements

- **Completed provider.** Each fetch returns a cached, already-completed task. Each row has 1,024 warmup calls followed by seven batches of 4,096 calls.
- **Delayed provider.** Each demanded fetch awaits `Task.Delay(1)`. Each row with reads has six warmup calls followed by seven batches of 24 calls. Skipped still uses the completed-profile batch size because it never calls the provider. Actual timer and scheduling delays vary.
- **Calls and Pending.** Calls is the total number of measured top-level requests. Pending counts tasks observed incomplete immediately after invocation. This check can race completion. The harness awaits each request before starting the next. Only the reads within a request can overlap.
- **Latency.** The table gives the median, minimum and maximum batch means in nanoseconds per request. The two hosts alternate which runs first. Every batch checks its result sum. Costs include the common harness, callbacks, generated frame setup, parsing, scheduling, timer waits and natural garbage collection. Release tiering is disabled for the consumer.
- **Allocation.** The median bytes per request come from process-wide `GC.GetTotalAllocatedBytes(precise: true)` deltas. Continuations may move between threads. Background managed allocations and batch bookkeeping can contribute. This metric excludes native allocations and does not measure retained heap size.

For repeatable comparisons, save the commit, runtime settings and several fresh runs from an idle machine. Use the completed profile to investigate setup costs. A skipped read can still incur export and frame allocation. The delayed profile illustrates scheduling under one synthetic delay. These measurements cannot predict HTTP latency or isolate an individual delegate's cost.
