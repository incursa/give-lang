# Scalar CIL boundary checks

These controls exercise the [legacy library emitter](../../Experiments/Library/Cil.md)
on wrapping 32-bit arithmetic. They cover code generation, static demand and
a warm call through a typed delegate. The [checked numeric deployment](../../Experiments/NumericHost/)
has its own validation, overflow semantics and measurements.

See [the paired results and offline replay](Results.md) for the two measured revisions.

## Check the active compiler

Use the .NET 10 SDK, Python 3.10+ and a little-endian host. Run from the
checkout root. These checks require no native compiler or benchmark cache.

```sh
dotnet run -c Release --project Experiments/Library -- test
python3 -B Benchmarks/CilLimits/run.py --check
```

The [generated-graph tests](../../Experiments/Library/CilTests.IntegerRegions.cs)
compare the optimized result with an ordinary getter control and a separate
calculation in topological order. A prerequisite on a total integer argument
forces the getter control. They cover 24 graphs including a 256-slot chain
of shared choices. They check the full IL size including private methods,
determinism, negative guards and isolation across calls.

The [source fixtures](fixture.py) are completed by the unmodified
[Count8 and Detect](../Discovery/BlackFrame.gv) functions. The driver
compares the two exported plans with the original project. Each
[probe](Program.cs) checks all 65,536 input pairs and 25 signed corner
pairs for every export before timing. It checks all 256 masks at the
31/32 pixel boundary, and requires a failure on zero pixels. Reflection
checks the emitted entry, all additional method sizes, private getter
counts and the inlining request. An unreachable divide must leave the
entry's IL identical to the original arithmetic.

| Cases | Variable under test |
| --- | --- |
| Linear32, Linear33 | Direct arithmetic, 61 and 63 result occurrences |
| Branch32, Branch33 | Tail selection, 62 and 64 occurrences, across the old slot limit |
| Fan64, Fan66 | 32 slots in both cases, one repeated operand changes the expanded size |
| Shared64, Shared66 | The same expansion boundary in only 11 slots |
| Base31, Dead32, UnusedDivision | Unused division before an otherwise identical chain of 29 or 30 operations |
| Cross, Nested | One calculation used in a branch and at a join, or inside both arms of a nested choice |
| Serial | The required settlement path through a 30-operation chain |
| Count8, Detect | Eight byte comparisons and a separate percentage calculation with a reachable division |

## Reproduce the comparison

The paired campaign uses the original release `82371e06f5bf3cbec84e5749ab8cd8cee6db2c8d`
and a named candidate in this repository. It needs Git, a supported Native AOT
toolchain and packages for the active .NET 10 runtime. Set `NUGET_PACKAGES`,
`GIVE_NUGET_SOURCE` and `GIVE_RUNTIME_VERSION` as in the
[release guide](../../Experiments/DeveloperPreview/Release.md) for offline builds.

```sh
candidate=$(git rev-parse HEAD)
python3 -B Benchmarks/CilLimits/run.py --measure tmp/limits --revision "$candidate"
python3 -B Benchmarks/CilLimits/run.py --verify tmp/limits/evidence.json
```

Choose a fresh directory. The driver takes `tmp/give-preview/measure.lock`
for the entire comparison. It builds each compiler from a Git archive and
compiles exactly the same source. The execution plan, API excluding the
library hash, runtime and CPU decisions must agree. The JIT deployment changes
only `Limits.dll`. Native AOT relinks each copy of that library into the same
probe source. Tiering is off and the logical .NET processor count is one.

Each of six rounds launches fresh JIT and Native AOT processes for each
revision. Odd rounds reverse both engine and revision order. Each process
alternates case order, warms up four complete batches and retains those
observations separately from twenty measured batches per export. No outlier
deletion. A batch runs all [Dense input pairs](../Native/run.py) through a
typed delegate and aggregates an ordered 32-bit digest. Count8 unpacks
the eight bytes of a pair. Detect maps each pair to an in-range pixel count
and acceptance threshold. The clock includes those conversions, the call
and digest. It excludes launch, file loading, shape and correctness checks,
allocation counters and output. The independent Python replay recalculates
the digests from the seed with arbitrary-precision intermediates.

Report the median of per-process medians, normalized to nanoseconds per pair.
Inspect each order and recheck repeatable increases above 10%. The measurements
describe these boundary cases, including delegate overhead. They supply no
votes to the [application scorecard](../Preview/) or the North Star portfolio.
Use [the project census](../LoweringAudit/) to see where a decision actually
occurs and [the discovery workload](../Discovery/) to measure complete frame
scans separately.
