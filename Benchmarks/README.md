# Give benchmark lab

Build new workloads with the projects and tools in this checkout. For earlier
results, use the [offline replay](History/README.md#replay-historical-results).
It pairs the recorded measurements with the original names and source bytes.

Use the .NET 10 SDK and Python 3.10+ from the repository root. Run one timing driver at a time per checkout. Correctness checks can be run independently. All measured outputs go under ignored `tmp/`. See the [baseline history](History/README.md) for recorded results and the [work area map](../docs/work/README.md) for responsibilities. Historical base is `9b6188d`. Use the complete current checkout to reproduce adaptive CIL.

Start with the [Give Developer Preview scorecard](Preview/) for two repeated captures of each measured revision, deployment targets, edit latency, memory, demand and concurrent service results. The [earlier offline scorecard](Scorecard/) covers 38 comparisons. [Rollup](Rollup/) measures grouped CSV revenue against Python DuckDB, [Ripgrep](Ripgrep/) measures early exits in fixed-string search, and [ScoreMore](ScoreMore/) adds irregular trees, duplicate files and dense arithmetic.

See the [integrated release comparison](Preview/Integrated.md) for the measured revisions, including Period after checked lowering. The [numeric study](MatchedDelta/), [conditional CIL](CilLimits/), [streaming and early exit](MatchedNext/) and [async service](MatchedNext/Service/) compare different work. Each has its own signatures, controls and raw evidence.

For the portable runner, start with [column and fold allocation](PortableTransfer/Results.md), the [paired elapsed study](PortableElapsed/Results.md) and [managed scalar ownership](PortableOwnership/Results.md). The allocation comparisons and elapsed trials answer different questions. Each report includes the offline replay and observed limitations.

## Workloads for testing language and model boundaries

- [jq](Jq/) compares fresh processes on integer streams with two filters and two maps. [StageProbe](StageProbe/) reuses those exact plans and inputs for in-memory interpreter and CIL checks. Compare decoder counts before interpreting timing differences.
- [Ninja](Ninja/) checks action starts, skips, unchanged outputs and failure recovery. [IncrementalChecks](../Experiments/IncrementalChecks/) replays the same workload with a fixed Give plan and an in-memory cache.
- [FFmpeg blackframe](Discovery/) exercises conditional output over groups of pixels. The matched scan and the complete application have different timing boundaries.

## First run

```sh
python3 Benchmarks/Cpu/check.py
dotnet run -c Release --project Benchmarks/CpuChecks
sh Benchmarks/Scheduler/run.sh
sh Benchmarks/SchedulerChecks/run.sh
python3 Benchmarks/compare.py
dotnet Benchmarks/Cpu/bin/Release/net10.0/Cpu.dll --trace > tmp/pair.json
python3 Benchmarks/Viewer/build.py tmp/scheduler-trace.json tmp/pair.json -o tmp/viewer.html
```

Open the local HTML file to explore the task graph and actual worker intervals. Use `python3 Benchmarks/Tooling/run.py --observe` for a source-to-execution check over live editor revisions. The two traces record different information. Only the plan scheduler supplies full task dependencies. Neither instrument reports every allocation or hardware instruction.

[Pair.msf](Cpu/Rules/Pair.msf) uses two ordinary assignments and addition. The compiler can keep the two sides inline or expose a fork at the final join. [The decision](../Experiments/Library/Cil.Cpu.cs) travels in `api.json` as `exports[].cpu`. [The execution policy](../Experiments/Runtime/CpuExecution.cs) profiles both operands, retains a shared spare-worker budget and joins before returning. Disjoint pure paths may run concurrently. The application supplies one CPU kernel per lane. No application thread management is needed for Pair. The C# control called `parallel` explicitly schedules a helper.

```text
  left, rounds             right, rounds
       |                         |
   Mix (slot 4)              Mix (slot 5)   ← same C# loop, independent calls
       +-----------+-------------+
               wrapping Add                 ← generated CIL
                    |
                  result
```

Use [compare.py](compare.py) with `--with-rust --batches 5 --repeat 11` to add the [locked Rust/Rayon controls](Rayon/) with Cargo. Reported warm times exclude setup. One process per cell per batch, 4 C# or 3 Rust warmups before samples, seed 1919 for case order, .NET tiering disabled and two logical processors exposed. The one-worker setting limits extra work, without CPU affinity. The summaries include medians and nearest-rank p95. Raw JSON includes commands, versions, hashes, individual samples and CPU and allocation counters when provided. Rust process counters are available separately through [the harness](Harness/). The checked pair always does 8 million updates per chain. The fused controls interleave both chains on one thread and share loop bookkeeping. Distinguish resident Rayon joins from externally dispatched calls. Trace runs and an independent rendezvous test are outside normal sample timings.

## Application cases and disclosure

Keep **A** (specified kernel or stage, comparing equivalent work) separate from **B** (whole process including startup, I/O and output). Require matching fixtures, work counters, algorithm and provider before attributing a difference to the scheduler. Dividing times across these categories is invalid. An absent metric is unmeasured. Keep synthetic and official data distinct. Benchmark only generated fixtures and explicitly designated public inputs. Never run file discovery over a home directory or a source checkout. Upstream drivers fetch pinned dependencies into ignored scratch. Each guide describes sources, licensing, toolchain and limits. Keep Task Bench results internal pending contact with the authors.

| Task | Language and plan | Who does the remaining work |
| --- | --- | --- |
| [Dedup](Dedup/) and [upstream](DedupReference/) | One item graph with projection, ordered claim, guarded deflate and ordered commit | [Generated driver and runtime](../Experiments/Library/Streams.md) own iteration, CPU scheduling and leases. Host supplies Rabin, SHA-1, table, zlib, sink and replay. [Compare historical loop](StreamParity/). |
| [Service incidents](StreamPilot/) | Reuse the same stream driver with opposite tag polarity | C# measures latency samples, tracks each service and renders incidents. [Runtime checks](StreamChecks/) exercise stop, drain, work bounds and receipt ordering. |
| [Duplicate files](Fclones/) and [upstream](FclonesReference/) | Bucket eligibility, window and stage gates, ordered callbacks | C# owns traversal, physical identity, SHA-256, regrouping, parallel loops and JSON. The Rust CLI also has a MetroHash control. |
| [Task Bench](TaskBench/) | Graphs constructed directly with no source frontend | Original native point kernels called by the [bounded scheduler](Scheduler/). Compare against the pinned OpenMP implementation. |
| [UTS](UTS/) and [dynamic plans](Dynamic/) | UTS branching rules compiled to CIL. Separate synthetic tree uses finite plan fragments. | C# owns UTS tree traversal and cooperative stealing. The synthetic experiment also uses host feedback. |
| [BOTS](BOTS/) | Upstream controls only | Original C/OpenMP tasks, verified independently with OMPT. |
| [Discovery](Discovery/) | FFmpeg blackframe predicates compiled to CIL | Host iteration, byte access and aggregation. Eight additional candidates are ranked proposals. |

### Reproduce the flagship comparisons

Follow the linked toolchain guides first. Use a fresh working directory for each run. These commands download public source, dependencies and two PARSEC core inputs. The alternating runner always creates its own generated directory.

```sh
python3 Benchmarks/DedupReference/run.py all
python3 -B Benchmarks/FclonesReference/build.py
python3 Benchmarks/AppChecks/check.py --build --target all
python3 Benchmarks/AppChecks/alternating.py --scale medium --repeat 10
python3 Benchmarks/Dedup/measure.py --reference tmp/dedup-reference --repeat 5 --out tmp/port-dedup.json
python3 -B Benchmarks/FclonesReference/run.py --scale all --repeat 5
python3 Benchmarks/Fclones/measure.py --profile ssd other > tmp/port-files.json
```

Use the exact `evidence.json` path printed by the fclones reference runner as the third report in [the cross-check](AppChecks/README.md). Hardware-specific SHA implementations, different worker pools, warm filesystem caches and different report formats may dominate elapsed time. Neither app currently uses the experimental CIL CPU fork for its main loop.

## Specialized runners

- [Harness](Harness/) records checked process samples, hashes, peak RSS, CPU and regression gates. [Audit](Audit/) tests measurement boundaries and tampering. [AppChecks](AppChecks/) supplies independent byte and segmentation oracles.
- [Cpu](Cpu/) and [CpuChecks](CpuChecks/) exercise the adaptive CIL backend. [Optimizer](Optimizer/) analyzes work, span, hypothetical batching and fusion without rewriting the graph. [Memory](Memory/) measures frame allocations, retained snapshots and indexed buffers.
- [SchedulerChecks](SchedulerChecks/) probes generated graphs, cancellations and upstream edges. [Contracts](Contracts/) tests structural substitution and borrow lifetimes. [Access](Access/) compares shared and exclusive provider claims with independent demand policies. These last two are experiments outside the language ABI.
- [NativeAot](NativeAot/) publishes a file-only .NET consumer. [Native](Native/) lowers a restricted integer plan directly to LLVM. [Wasm](Wasm/) combines Wasm kernels with a JavaScript worker pool. Their support boundaries and dispatch policies differ.
- [Viewer](Viewer/) consumes actual trace JSON. [Tooling](Tooling/) cross-checks the language server, generated source ranges and CPU observations.
