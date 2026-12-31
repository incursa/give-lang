# CPU scheduler correctness checks

Run from the repository root with .NET 10 and a POSIX shell. The first command uses generated inputs only. The second pair adds the eleven small Task Bench shapes and requires [the Task Bench adapter](../TaskBench/), a C/C++ toolchain, OpenMP and access to the pinned public repository on first use.

```sh
sh Benchmarks/SchedulerChecks/run.sh

python3 Benchmarks/TaskBench/run.py --check --scheduler
sh Benchmarks/SchedulerChecks/run.sh --taskbench > tmp/scheduler-adversary.json
```

The launcher builds with at most two MSBuild workers. It writes JSON to stdout on success and exits nonzero on any discrepancy, including a missing requested plan. The optional check reads `tmp/taskbench/plans`. Without that flag the report has `taskBench: null`. Run with `DOTNET_PROCESSOR_COUNT=1` or `2` to vary the runtime's processor count. This setting does not pin physical cores.

## What runs

* **A — matched kernel.** C# callbacks run two unsigned 32-bit xorshift chains and add the results modulo 2³². A separate oracle composes the 32 basis-vector transformations by squaring over GF(2). Both operands and the sum must agree. At 8 million rounds per seed the sum is 2918781402. Unequal lengths exercise work skew.
* **B — synthetic application.** The scheduler CLI exports its entire ten-slot skew plan. This host checks the two-stage fork, addition, status-only permission, unused work and final value 3617886483 against an independent expression. Nine slots complete and one is skipped. This is a small synthetic graph. It provides no application throughput measurement.
* **Adversarial DAGs.** An independent reverse demand walk and forward sequential pass predict each slot's outcome. Callbacks verify input order, repeated operands, completion of every prerequisite and exactly-once admission. Cases include a 256-slot chain and fan-in, 32 generated DAGs, unreachable failures and simultaneous independent faults. Trace checks compare ready, start and finish order. Negative controls distinguish malformed plans from unsupported effects, guards and selection.
* **Cancellation.** Cases distinguish pre-cancel, matching and foreign cancellation exceptions, late success and late failure. A two-lane rendezvous forces one in-flight callback to stop and the other to fail. Both must drain before return. The rendezvous has a 15-second watchdog and requires a pool helper. Severe thread starvation can fail that check.
* **Task Bench.** Independent coordinate rules check point names, ordered inputs and every completion sink. The runner drops one sink and removes an edge or mutates a label in each shape to ensure structurally valid wrong graphs fail. It then exercises each original graph under one and two workers with synthetic ID callbacks, including injected failures. The separate adapter runs the actual native kernels. This checker uses no native callback or compiler frontend.

All computation here is host C# over the [plan model](../../Experiments/Computation/Plan.cs) and [CPU executor](../Scheduler/). Worker budgets apply per invocation. Started and completed include arguments and constants. Skipped counts outside-demand slots, blocked counts failed dependencies, and abandoned counts unstarted work left by cancellation. Peak counts in-flight slots. Queued counts helper dispatches and varies across runs. A serial dependency chain cannot benefit from more workers. A high dispatch count alone cannot establish a bottleneck. The checks instrument every step and make no timing claims.

## Provenance

Generated inputs use seed 170019. The optional topology oracle targets [Stanford Task Bench core](https://github.com/StanfordLegion/task-bench/blob/36aa7770655213789a1e46104397a42d0b0bbba8/core/core.cc), copyright Stanford University, [Apache 2.0](https://github.com/StanfordLegion/task-bench/blob/36aa7770655213789a1e46104397a42d0b0bbba8/LICENSE.txt). No upstream source or plans are vendored here. Defaults are graph 0, radix 3 and period 3. The 24 random-nearest masks are generated reference data for little-endian LP64. For each phase and point, include self and each adjacent in-bounds producer y whose [random_uniform](https://github.com/StanfordLegion/task-bench/blob/36aa7770655213789a1e46104397a42d0b0bbba8/core/core_random.c) over five native longs `[0, 3, phase, y, point]` is below 0.25. Bit y identifies the producer. These fixtures cover the pinned shapes only.
