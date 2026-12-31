# Task Bench graphs through Monad.Computation

From the repository root, use Python 3.10+, Git, .NET SDK 10, a C/C++ toolchain and OpenMP. On macOS the driver uses Apple Clang with an existing Homebrew libomp or `LIBOMP_PREFIX`. Linux assumes a compiler with `-fopenmp`. The first build fetches the pinned upstream commit into `tmp/taskbench/upstream`. All generated files stay under `tmp/taskbench/`.

```sh
python3 Benchmarks/TaskBench/run.py --check
python3 -B Benchmarks/TaskBench/test.py
python3 Benchmarks/TaskBench/run.py --scheduler --samples 9
```

After the build, run `python3 -B Benchmarks/TaskBench/extra.py` for separate upstream OpenMP memory and load-imbalance controls. It writes `tmp/taskbench/extra.json`. The managed plan bridge currently accepts only empty and compute kernels. It would need per-worker scratch and kernel parameters to run these extra cases.

The last command includes the sibling `Benchmarks/Scheduler` project. Omit `--scheduler` for a standalone sweep. Add it to `--check` for correctness checks with that executor. Run the test command after either build. It uses the most recent executable. When integrating, exclude `Benchmarks/**/*.cs` from the root executable's source glob. For an isolated integration build the optional environment variable `SchedulerProject` can point to the scheduler project relative to this directory.

## What runs

[StanfordLegion/task-bench at 36aa777](https://github.com/StanfordLegion/task-bench/tree/36aa7770655213789a1e46104397a42d0b0bbba8) supplies the unmodified C++ graph, kernels and OpenMP main. The local [bridge](bridge.cc) prebinds one upstream output pair per point and ordered pointers to its inputs. It looks up inclusive dependency spans in the preceding active timestep, including clipped domains. The native serial loop is a local control. It shares the same compiled upstream point implementation with the managed hosts.

[Program.cs](Program.cs) directly builds a plan and portable v1 document. There is no MonadSharp source, frontend or generated CIL backend in this experiment. Each pure Apply named `p<t>_<x>` returns the one-based ID of its graph-local buffer. `Inputs` carries the upstream ordering. Bindings own the graph and kernel configuration, which must match the export. A final int constant 0 has `After` edges to **all** sinks, including otherwise dead points in trees. This extra completion slot consumes one of 256 slots and contributes no upstream point or input edge.

```text
OpenMP -vv  ── forward lists, reverse lists, totals ──┐
                                                     compare
TaskGraph ── bridge ── Plan.Create ── wire round trip ┘
                              └── managed host ── execute_point
```

The fixed matrix uses width 8 and 16 steps for trivial, both 1D stencils, dom, tree, fft, all_to_all, nearest, spread and random_nearest. Width 1 and 128 steps make no_comm a single chain. Defaults include radix 3, fraction 0.25 and period 3 where applicable. Avoid increasing OpenMP fan-in beyond nine inputs in this upstream main.

## Evidence and scope

* `plans/*.json` and `reference/*.txt` are paired by type, width and steps. The driver checks every point, ordered input, reverse edge, sink, result and total. It exercises each host with poisoned output buffers, checks all output coordinates, audits managed invocation counts and verifies handles in the interpreter and scheduler. Upstream assertions remain enabled. The extra tests exercise 1, 255 and 256 points, corrupt order, edges, reverse listings and completion, and replay compute work on every graph.
* `checks.json` or `evidence.json` records machine, source hashes, commands, graph hashes and workload counts. Save the directory together when comparing runs. Fresh OpenMP listings include volatile addresses and timings. Each run regenerates them.
* **A** records warm elapsed ticks, frequency, batch size and median wall ns per upstream point. Three warmups follow a separate audit. Sample order rotates. The native loop calls the bridge once per graph. Managed hosts cross it once per point. The serial and level controls specialize fully demanded pure graphs. The latter uses a barrier per depth and parallel loops capped at two. The linked repository interpreter uses synchronous bindings and includes validation and demand construction each run. Optional cpu1/cpu2 use the prepared CPU plan with default grain 1 and one or two workers. Counters come from the untimed audit, include completion and require zero skips. A queued helper can miss short work. Timings exclude plan creation, binding, reset and final output scans.
* **B** records fresh process wall ns, including startup, graph construction, checking and exit. OpenMP runs with `-worker 1` and `-worker 2`. The managed app executes one plan with cpu2 or, without the scheduler, the level control. One discarded process per variant precedes rotated trials. OpenMP's own reported seconds cover its parallel region including task creation and team entry, with microsecond clock resolution. Do not treat these as warm managed timings.
* **thresholds** uses a discrete median variant of the relative efficiency calculation in [chart_metg.py](https://github.com/StanfordLegion/task-bench/blob/36aa7770655213789a1e46104397a42d0b0bbba8/scripts/chart_metg.py). For positive iterations i and median elapsed T, efficiency is `i × T(16384) / (16384 × T(i))`. Report the smallest observed requested-worker ns per point at or above 50%. Suppress unbracketed results and curves reaching 150%. OpenMP uses its internal clock. This measures each implementation against its own coarse throughput. A serial chain may clear the threshold without any parallel speedup.

Iteration 0 selects empty. Positive counts select upstream compute_bound. Its floating-point recurrence can overflow, and the upstream harness checks input/output coordinates without retaining a numerical kernel result. Treat this as a scheduling workload. Results are exploratory under contention, without affinity, core class control, cluster execution or large graphs. There is no automatic task fusion or calibration in this adapter.

Upstream code is [Apache-2.0](https://github.com/StanfordLegion/task-bench/blob/36aa7770655213789a1e46104397a42d0b0bbba8/LICENSE.txt), with Stanford University and Los Alamos National Laboratory notices in the sources. The included [SipHash implementation](https://github.com/StanfordLegion/task-bench/blob/36aa7770655213789a1e46104397a42d0b0bbba8/core/siphash.c) by Jean-Philippe Aumasson and Daniel J. Bernstein carries a CC0 dedication. No upstream sources are vendored. The [authors request contact before publishing results](https://github.com/StanfordLegion/task-bench/blob/36aa7770655213789a1e46104397a42d0b0bbba8/README.md). Keep local results private. This repository includes the adapter and its tests and omits Task Bench measurements.
