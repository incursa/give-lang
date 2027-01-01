# Automatic CPU scheduling checks

From the repository root with the .NET 10 SDK, run

```sh
dotnet build -m:1 -c Release Benchmarks/CpuChecks
dotnet Benchmarks/CpuChecks/bin/Release/net10.0/CpuChecks.dll
```

MSBuild compiles [Probe.msf](Rules/Probe.msf) into a CIL library. The C# consumer calls its public methods directly and reads the matching `api.json` in the output directory. Each process starts with fresh cost estimates.

## What the checks establish

- **Static eligibility.** All 15 exports have an expected strategy and reason. For the six adaptive pairs, the static operand slots must match the result's inputs in order. Shared computation, a conditional dependency, an explicit serial order, a callback at the root and asynchronous effects each exercise exclusions. A repeated parameter can feed two independent calls.
- **Demand.** The suite rejects a speculative read or an unselected callback, missing ordered work, and a repeated shared callback. A discarded third callback must stay dormant even when the result has two expensive operands.
- **Runtime decisions.** The first eligible pair runs inline to collect a sample. A pair of trivial calls and an expensive call paired with a trivial one should settle below the 75 µs grain threshold. Two expensive calls use 8 million mixing iterations apiece to warm the site before a gate requires both callbacks to enter on distinct managed threads.
- **Inline allocation.** With one worker, a cached identity callback and tracing disabled, at least one of two warmed batches of 8,192 cheap calls must allocate zero managed bytes on the calling thread. This checks for accidental per-call boxing or closures in the generated integer path.
- **Isolation.** Related invocations with a two-worker limit share one spare worker. A concurrent call proceeds inline when that worker is busy. Nested pairs stay on their caller's thread. Mutable array copies are distinct across siblings, and concatenation preserves operand order.
- **Failure.** The fixture declares the right operand first and returns the left operand first. With one worker, a left failure prevents right entry. After a fork, either failure must await the sibling. If both fail, a right failure observed first must still yield the original left exception. A subsequent fork checks that capacity was returned.

The gates and deliberate callback instrumentation are test probes. A real pure callback must be safe to run concurrently and independent of other callbacks. A ten-second gate deadline bounds stalls. The checks require a responsive thread pool and can be affected by extreme host load. They establish overlap and ordering without asserting a speedup. For timing runs use [Cpu](../Cpu/).
