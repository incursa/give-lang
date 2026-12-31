# Bounded CPU plan executor

Run from the repository root with the .NET 10 SDK and a POSIX shell.

```sh
sh Benchmarks/Scheduler/run.sh
```

The script builds with at most two MSBuild workers, runs checks, then writes four files under `tmp/`.

| File | Evidence |
| --- | --- |
| `scheduler-checks.json` | Assertions passed, generator seed and size |
| `scheduler-plan.json` | Synthetic skew graph in the portable plan format |
| `scheduler-trace.json` | One separate skew execution, logical worker IDs and relative nanoseconds |
| `scheduler-samples.json` | Warm sample times, result anchors and last-in-batch counters |

The [project](Scheduler.csproj) can also be referenced from another .NET 10 project. Its sole project dependency is [Monad.Computation](../../Experiments/Computation/Plan.cs). This example computes two independent squares before adding them.

```csharp
using Monad.Computation;
using Monad.Scheduler;

var plan = Plan.Create([
    new(1, Form.Argument, "a", "int", [], [], [], Literal: 0),
    new(2, Form.Argument, "b", "int", [], [], [], Literal: 1),
    new(3, Form.Apply, "square", "int", [1], [], []),
    new(4, Form.Apply, "square", "int", [2], [], []),
    new(5, Form.Apply, "add", "int", [3, 4], [], [])
], 5);
var prepared = new CpuPlan(plan);
var report = prepared.Run((op, values, token) => op.Name == "square"
    ? values[0] * values[0] : values[0] + values[1],
    arguments: [3, 4], workers: 2, trace: true);
if (report.Success) Console.WriteLine(report.Value); // 25
```

## Contract and limits

- Input is a static, pure [Plan](../../Experiments/Computation/Plan.cs) with 1–256 activities. Construction rejects reads, ordered effects, guards and Select, even outside the result closure. A host must bind its own operation names, scalar encodings and type checks. Argument and constant slots are materialized directly. Apply invokes a synchronous, thread-safe kernel with ordered signed 64-bit operands. Keep arguments immutable during the call.
- Preparation computes the root closure, distinct predecessor sets, reverse edges and a saturating estimate of the longest remaining path. Repeated operands are preserved for the kernel. Both Inputs and After require success. A repeated edge signals readiness once. Each run owns its state and reuses the immutable analysis.
- Lane 0 belongs to the caller. The budget is 1–256 lanes per invocation. Ready cheap work runs inline. Among equally eligible kinds, longer estimated paths take priority, then lower slot ID. The cost callback supplies nonnegative estimates for demanded Apply slots, default 1. Grain uses the same units, default 1. One worker, a total chain or fewer than two qualifying operations uses a direct topological loop.
- Helpers are scheduled on the default .NET task scheduler as heavy work becomes available. All lanes pull from the same ready queue. A delayed helper reserves no activity, and helpers exit when the queue empties. The caller waits only for active work or for helper tasks to return. Direct synchronous runs nested inside a kernel reuse that lane. Separate invocations, tasks created by the host and native threads inside a callback have independent budgets.
- A failure blocks dependents and leaves independent demand intact. Errors retain the original exceptions in slot order. Once cancellation is observed, admissions stop and the executor waits for admitted callbacks to return. An OperationCanceledException counts as stopped only with the requested invocation token. Late failures remain in Errors. Use Value only on Success. The executor cannot interrupt a noncooperative callback or guarantee progress if a callback waits on another queued callback.
- Started counts admitted slots including constants and arguments. Completed counts successful slots. Started equals Completed + Failed + Stopped. The plan size equals Started + Skipped + Blocked + Abandoned. Skipped is outside the closure, Blocked follows a failed prerequisite, and Abandoned is waiting work left at cancellation.
- Queued counts pool dispatches over the run. Peak counts admitted slots in flight, including publication overhead. Neither measures physical core use or steals. A trace records readiness after the final dependency publishes, admission, and end of computation before publication. A logical lane can use different pool threads over time. Null indicates an absent event. ElapsedNs covers execution through drain, before materializing the final report.

## What the timings include

[Workloads.cs](Workloads.cs) constructs both plans and implements all kernels in C#. No source frontend, generated CIL export, external service, downloaded input or upstream benchmark suite participates.

**A, matched kernel.** Each unsigned 32-bit chain uses shifts 13, 17, 5 from seeds 123456789 and 987654321. The pair adds the two results modulo 2^32. At 8 million rounds the component results are 2190678960 and 728102442, giving 2918781402. Compare direct sequential execution, one Task.Run plus the caller, and prepared plans with one or two lanes. The grain of 50,000 iterations is an illustrative test policy. The sweep includes zero rounds to expose scheduling overhead.

**B, synthetic application.** The complete in-memory graph has a long chain and a shorter branch that forks, rejoins and waits for the long chain through After before running its tail. It returns 3617886483. Nine of ten slots execute. The unused Apply would throw if reached. Compare the direct calculation to one and two lanes on this same workload.

Each row warms up three times, then measures seven batches. Values are checked on every invocation. Durations are nanoseconds per invocation including dispatch, computation, join and return checks. Plan preparation, tracing, process startup and serialization are outside the warm timing. Only the final invocation of each batch contributes the per-batch peak and queue counters. The fixed variant order and shared machine make these exploratory figures.

For a fresh-process comparison, use the built DLL. The harness checks standard output and records separate timing including startup and exit.

```sh
python3 Benchmarks/Harness/run.py --name scheduler --track A --variant plan \
  --source 9b6188d-r19-07 --input generated-xorshift --workers 2 \
  --expect-json '{"rounds":8000000,"pair":2918781402,"reps":1}' --metrics-key metrics \
  --warmup 1 --repeat 5 --out tmp/scheduler-harness.json -- \
  dotnet Benchmarks/Scheduler/bin/Release/net10.0/Monad.Scheduler.dll --pair plan 8000000 2
```

## Review and evidence boundaries

[Checks.cs](Checks.cs) checks fixed anchors, one- and two-lane policy, nested calls, a two-body rendezvous, failure propagation, foreign cancellation, late fault drain and policy rejection. It also compares 64 deterministic 256-slot DAGs to direct topological evaluation. A 15-second watchdog detects a stalled rendezvous. No speed threshold is asserted.

The [.NET 10 pool implementation](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Private.CoreLib/src/System/Threading/ThreadPoolWorkQueue.cs) already has local queues and work stealing. This experiment leaves helper placement to that runtime. A monitor protects DAG admission and publication, so contended tiny tasks and frequent forks can cost more than their work. Dynamic DFS frontiers, ordered streams, resource arbitration, preemption and runtime-wide fairness remain outside this experiment. The implementation is original project code using the supplied xorshift recipe. No third-party code or datasets were copied.
