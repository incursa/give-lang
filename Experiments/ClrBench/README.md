# Measuring a C# callback from MonadSharp

Run from the repository root with a .NET 10 SDK and a POSIX shell.

```sh
sh Experiments/ClrBench/run.sh --check
sh Experiments/ClrBench/run.sh
```

The first command runs only correctness checks. The second repeats those checks before measuring. Redirect stdout to save the environment and table. Build logs go to stderr. The script builds in a fresh directory under `tmp`, restores from an empty local feed using the installed SDK, and removes its temporary files on exit. There are no HTTP calls or external package dependencies.

## What crosses the boundary

The library compiler turns [Baseline.msf](Baseline.msf) and its [project](Baseline.msproj.json) into `Baseline.dll`. The [C# consumer](ClrBench.csproj) references that DLL and `Monad.Runtime.dll` by file path. At each call the consumer supplies a cached, synchronous delegate. For example, `Baseline.PriceJson(10, "{\"rate\":13}", RateJson.Parse)` returns 140. C# calls the generated method, which invokes the caller's C# parser once.

| Work | Paths and expected behavior |
| --- | --- |
| Read JSON | Direct C# and the generated `ReadRate` callback use the same [RateJson.Parse](../ClrInterop/Consumer/RateJson.cs) source. It deserializes a dictionary with System.Text.Json and checks the rate. |
| Bulk price | Orders of 10–15 units need the parsed rate. The result is units times (rate + 1). |
| Skip JSON | Orders of 4–9 units cost 12 per unit. The parser is declared before the branch in the source. Its result has no consumer on the retail path, so even malformed JSON can be skipped. The generated entry point still validates its text and delegate arguments. |
| Arithmetic | Direct C#, generated local arithmetic and a generated call to the same C# arithmetic routine evaluate `(number * 17 + 5) % 97` with signed 32-bit wraparound. The local path uses the runtime's remainder operation. No JSON participates. |

[Program.cs](Program.cs) checks every path on eight fixed inputs, including both signed integer extremes. Untimed counters verify zero or one parse, malformed bulk JSON must propagate a failure, and replacement delegates must change the corresponding results.

## Reading the table

Each row warms up for 16,384 calls. Nine rounds of 131,072 calls rotate the starting row so each path runs once in every position. Every batch consumes its results through a checksum checked outside the timed region. The table gives the median, minimum and maximum **batch means** in nanoseconds per call and the median managed bytes allocated per call on the current thread.

The loop, fixture indexing, common harness delegate, normal garbage collections, generated argument checks and any demanded parser work are included. Compilation, process startup, input construction, callback construction and reporting are excluded. Release builds disable tiered compilation for the consumer. Repeat on an idle machine and record the revision and runtime overrides alongside the printed environment.

These measurements cover small, repeated, in-memory inputs. The generated and direct paths can differ in JIT inlining and boundary validation. Their difference cannot isolate the cost of a delegate invocation. Native allocations, other threads, network latency and asynchronous scheduling are outside this experiment.
