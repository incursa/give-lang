# N-Queens with generated traversal and decisions

Run from the repository root on macOS with Python 3.10+, the .NET 10 SDK, curl, Clang and Homebrew libomp with OMPT. The [BOTS driver](../BOTS/README.md) also accepts `LIBOMP_PREFIX`. The first run fetches and verifies the public source archive. Both drivers share `tmp/bots`, so run them separately. Inputs are generated in memory.

```sh
python3 Benchmarks/Queens/compare.py
python3 Benchmarks/Queens/compare.py --check
dotnet tmp/queens/build/bin/Queens/release/Queens.dll direct 12 3 2
```

The two reports are [evidence.json](../../tmp/queens/evidence.json) and [checks.json](../../tmp/queens/checks.json). The last example runs one search after building. Arguments select `direct`, `cil`, `host` or `call`, board width 1–12, frontier depth 1–4 and worker limit 1–256. Use `--repeat 5` on the timing driver to change its three measured rounds.

Use `direct 12 1 4 --dynamic --trace` to allow bounded redistribution and
write a diagnostic capture with the counts. The [traversal viewer](../../Experiments/PlanViewer/README.md#traversal-timelines)
can open it. Leave tracing off for timings. [Matched predicate controls](../QueensDiagnosis/)
compare equivalent arithmetic and different loop layouts.

## What is comparable

Every implementation tries every column in order for each valid partial board. Each attempt scans all occupied row pairs in the order of BOTS `ok`, stopping at the first equal column or diagonal. There is no symmetry reduction, cached attack set or bitmask acceleration in the timed search. Every solution counts, including reflections.

| Component | Work |
|---|---|
| [Queens.msf](Rules/Queens.msf) | `Attacks` decides each pair. `Decide` rejects, counts a solution, queues a prefix or continues the search. Both compile to synchronous 13-node graphs with guards, arithmetic and selections, without CLR imports. |
| [Direct CIL](../../Experiments/Library/PrefixSearch.md) | `direct` executes both rules and the recursive traversal in PrefixSearch.dll. The .NET runtime library allocates private storage, queues prefixes, invokes Map and combines counts. The host passes sizes and prints results. |
| [C# host](Program.cs) | For `cil`, `host` and `call`, owns the recursive traversal, byte arrays, pair enumeration, early exits, action dispatch, copies, counters, summation and process I/O. Each queued board has its own array. The host selects a depth, calls Map once and sets the worker limit. |
| [Monad.Runtime](../../Experiments/Runtime/CollectionExecution.cs) | `CollectionExecution.Map` distributes valid prefixes within `CpuExecution.Limit`, including the caller. Each subtree then runs locally. The compiler exposes no CPU fork here. The direct mode wraps the two rule plans in a prefix search plan. Explore the [separate predicate controls](../QueensProfile/) to isolate expression and counter costs. |
| C# controls | `host` runs ordinary C# predicates. `call` wraps the same predicates in two non-inlined integer methods matching the generated signatures. All three use the same generic traversal and counters. |
| Upstream C | Separate serial and OpenMP BOTS kernels. Manual cutoff three spawns each candidate before testing it, including invalid candidates. OpenMP uses nested tasks and waits. The managed host instead constructs a flat frontier of accepted prefixes serially. |

At N=12 the managed traversal performs 10,103,868 placement decisions and 284,436,724 pair tests. It rejects 9,247,680 placements, queues 756 valid prefixes at depth three and counts 14,200 complete boards. Each queued array copies 12 bytes including scratch space. The native diagnostic records 1,476 explicit OpenMP tasks, including 598 rejected placements, and 879 taskwait events. Rejection is executed work. Its descendants never enter the scheduler. Map items and OpenMP tasks are different units. No application cancellation or scheduler skip is requested.

## Measurement boundaries

- **A, full search.** BOTS times `find_queens` via its own microsecond timer. The managed stopwatch surrounds the selected search entry point from empty board through frontier construction, scheduling, subtree searches, join and reduction. Verification and output follow the timer on both sides. Managed A includes work counters, thread ID capture and any first-use JIT in that region. No prepared frontier or cached solutions are passed in.
- **B, whole process.** Python measures launch through stdout capture and exit, including A. It records child CPU times. Managed JSON and native result rows differ. Compilation, network and diagnostic probes are outside both intervals.
- A seeded shuffle sets launch order, reversed each round. One discarded round warms filesystem caches. Each sample starts a fresh process. Tiered compilation is disabled. Managed processor count and the runtime limit match the requested width. Native runs disable dynamic team sizing. No CPU affinity is assumed. The managed allocation delta covers the whole process during A. Thread IDs measure participation and do not prove simultaneous execution.

## Verification

`--check` compares all 1,584 column and distance triples and 624 decision tuples for the supported domain. It rejects seven invalid CLI requests and exercises empty frontiers, zero solutions, cutoff at completion, multiple widths and the full N=12 case. The 32 managed runs and 16 native diagnostics use the same eight input configurations. The runner checks each generated DLL against the compiler's API hashes and checks that both plans contain selections with no imports.

The independent Python oracle batches columns as bits. For a valid prefix of length d, each candidate surviving to row i incurs d − i comparisons before reaching the new queen. Removing the attacked bits after charging those comparisons predicts the exact early-exit work. A separate [bitmask recursion](../BOTS/audit.py) checks every depth count. Every measured and warmup run requires the expected result. Native checks use BOTS `-c` plus a separate OMPT build to expose the numeric count and actual team. Managed CIL counts follow from the call sites and measured loop counters, without a tracing callback.

## Compare compiler revisions

For an optional paired experiment build a trusted earlier CLI in a separate directory.
Use the same project file and arguments for both versions. This example requires the
local research history. Results go in the same report as the default matrix.

```sh
mkdir -p tmp
old=$(mktemp -d "$PWD/tmp/queens-base.XXXXXX")
git archive 9c93bc3 | tar -xf - -C "$old"
dotnet build "$old/Experiments/Library" -c Release -m:2
python3 -B Benchmarks/Queens/compare.py --repeat 6 --baseline-compiler "$old/Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
```

The paired driver requires identical exported graph descriptions and checks the
earlier rules DLL digest against that compiler's API document. It uses the current
host and runtime binaries for both arms and swaps only the generated rules DLL
in a temporary copy. It repeats the predicate sweep, then includes the earlier
assembly as `baseline` in the same shuffled series. Record the compiler revision
as well as the hashes. Reject comparisons where the older graph or ABI differs.

The plan's `cpu.strategy = inline` describes scheduling. To check whether the
JIT actually inlines a predicate, inspect the calls in the hot loop separately
from timings. On ARM64 the compact emitter allowed the JIT to branch directly
on column and diagonal comparisons.

```sh
for engine in cil host call; do
  DOTNET_PROCESSOR_COUNT=1 DOTNET_TieredCompilation=0 \
  DOTNET_JitDisasm='Queens.Rules:* Search:Conflict* Boundary:*' \
  DOTNET_JitStdOutFile="$PWD/tmp/queens/inspection-$engine.txt" \
  dotnet tmp/queens/build/bin/Queens/release/Queens.dll "$engine" 8 3 1
done
```

## Attribution

[Barcelona OpenMP Tasks Suite](https://github.com/bsc-pm/bots/tree/2607a695128727a3f6c98754367705443663136d) revision `2607a695128727a3f6c98754367705443663136d`, GPL-2.0-or-later per source headers. Copyright 2009 Barcelona Supercomputing Center and Universitat Politècnica de Catalunya. N-Queens credits Keith Randall, Cilk, MIT and Matteo Frigo (2000). See [upstream license](https://github.com/bsc-pm/bots/blob/2607a695128727a3f6c98754367705443663136d/LICENSE) and [archive digest and build procedure](../BOTS/README.md). Only the reference builds use fetched C code. The managed search implements the algorithm locally.
