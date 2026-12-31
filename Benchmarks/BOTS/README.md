# Barcelona OpenMP Tasks Suite references

Run from the repository root with Python 3.10+, curl, Clang and LLVM libomp. Tested on macOS with Apple Clang and Homebrew libomp. Set `LIBOMP_PREFIX` to the library prefix to bypass Homebrew discovery. Linux Clang with libomp is supported by the build flags but untested. The diagnostic run requires the OMPT headers and callbacks.

```sh
python3 Benchmarks/BOTS/run.py --threads 1 2 4 8
python3 Benchmarks/BOTS/run.py --check --threads 1 2 4 8
```

Omit `--threads` for 1, 2 and 4 where available. The commands write [timings](../../tmp/bots/evidence.json) and [checks](../../tmp/bots/checks.json) under ignored `tmp/bots/`. The first run downloads a pinned archive. Later runs recheck its SHA-256 and rebuild from it offline, one compiler invocation at a time. Use one runner at a time per checkout. All inputs are generated in memory.

## What ran

[Upstream BOTS](https://github.com/bsc-pm/bots/tree/2607a695128727a3f6c98754367705443663136d) at `2607a695128727a3f6c98754367705443663136d`, archive SHA-256 `7bac494ad5d284adcb486a43a322eb3533d5cc7e0f24295c8cd5caa3ba76742d`. The C source headers specify GPL-2.0-or-later. See the [upstream license](https://github.com/bsc-pm/bots/blob/2607a695128727a3f6c98754367705443663136d/LICENSE). Copyright 2009 Barcelona Supercomputing Center and Universitat Politècnica de Catalunya. Both kernels credit the Cilk project, MIT and Matteo Frigo (2000), with Keith Randall credited for N-Queens. Keep fetched sources, linked diagnostic builds and binaries local.

The timed executables compile the upstream `common/bots_main.c`, `common/bots_common.c` and each kernel directly with `-O3 -std=gnu11`. Serial uses the separate `serial/` sources. OpenMP uses `omp-tasks/` with untied tasks and one parallel team, including nested tasks. The Python driver sets the thread count and limit, disables dynamic resizing and nested teams, and launches one process at a time. BOTS owns the algorithm, shared memory, task creation, joins and output checks. Clang lowers explicit pragmas and libomp schedules the work. **No MonadSharp source, plan, automatic parallelization, runtime, BCL or C# callback participates.**

* **A, matched kernel.** The upstream `KERNEL_CALL` wall timer uses microseconds from `gettimeofday`. It includes the parallel region and any first team creation there. Sort initialization and verification are outside it.
* **B, whole application.** Monotonic time from process spawn through exit includes A, startup, generated inputs, verification and writing the result row. It excludes download, compilation and parsing output. Each sample also records child user and system time and peak RSS. A and B measure the same invocation and must not be added.
* Each round shuffles variants with a seeded generator. One fresh process per variant warms caches, then five fresh processes per variant contribute to medians by default (`--repeat`). No JIT, managed allocations or GC. Caches and affinity are uncontrolled. Each report includes the build, runtime environment overrides and runner hashes. Throughput is the reciprocal of median duration in runs per second.

## Exploratory host results

Apple M4 Pro, 14 logical CPUs, Apple Clang 21.0.0, libomp 22.1.8. Shared host under contention. Cells give median **A / B in milliseconds**. Serial N-Queens has no cutoff and is shared across its three comparisons. Counts come from separate untimed builds.

| Workload | Serial | OMP 1 | OMP 2 | OMP 4 | OMP 8 | Tasks / waits |
|---|---:|---:|---:|---:|---:|---:|
| Sort 2048 | 51.388 / 55.586 | 52.805 / 58.659 | 26.180 / 31.899 | 13.382 / 19.060 | 6.988 / 12.709 | 6481 / 2899 |
| Sort 8192 | 50.564 / 55.066 | 50.434 / 56.181 | 25.433 / 31.235 | 12.930 / 18.671 | 6.846 / 12.739 | 1283 / 556 |
| Queens depth 1 | 151.830 / 154.265 | 154.631 / 158.401 | 78.153 / 81.746 | 41.288 / 44.640 | 27.045 / 30.619 | 12 / 13 |
| Queens depth 3 | same | 154.727 / 158.522 | 77.413 / 81.080 | 38.822 / 42.649 | 19.928 / 23.676 | 1476 / 879 |
| Queens depth 4 | same | 154.398 / 157.863 | 77.287 / 81.074 | 38.736 / 42.428 | 20.358 / 24.143 | 10548 / 4959 |

**Sort** shuffles 1,048,576 C longs with upstream seed 1 and uses an equal scratch array (16 MiB combined on this host). It splits into quarters until size is strictly below Q (`-a`), then uses quicksort with insertion cutoff 20 (`-b`). A merge becomes sequential when its smaller range has at most M elements (`-y`). Q and M move together here. Raising them reduced task creation by about 80% with similar eight-thread process times. The default kernel scaled by 7.35× versus 4.37× for the process. Serial input setup and process overhead remain visible.

**N-Queens** searches a 12×12 board. With `MANUAL_CUTOFF`, each valid prefix at depth below `-x` creates 12 candidates. At the cutoff it checks the next row locally and descends serially. Depth one exposes just 12 uneven subtrees to eight workers. Depth three reduced the median kernel time by 7.1 ms at eight threads. Depth four added 9,072 tasks with no clear gain. This small sample cannot establish an optimal cutoff or isolate scheduler overhead, cache effects, critical path, actual memory traffic or time blocked in waits.

## Second pass and failure checks

Every timing requires `-c` and an exact successful output row with matching model, parameters, thread maximum, cutoff and a positive time. BOTS exits zero even when verification fails. The runner rejects bad rows. The seven parser controls in [audit.py](audit.py) are synthetic tests only.

The separate `--check` build wraps the upstream entry point in [probe.c](probe.c). OMPT counts the actual team size, threads completing explicit tasks, explicit creates and completions, and taskwait begins. BOTS's own Nodes fields stay zero here. A wait can return immediately. Timed binaries disable OMPT and report the maximum thread count only.

The commands above passed 23 configurations with 115 samples plus 23 warmups, then 42 diagnostic cases and seven negative parser controls. All requested threads completed work in each main OpenMP diagnostic. Every explicit creation matched a completion in aggregate.

* Sort checks every position against `0..N-1`. Extra sizes 2048, 2049, 8195 and 65537 exercise threshold equality and uneven quarters. For S recursive sort splits and M recursive merge splits, the task count must equal `1 + 6S + 2M` and waits equal `2S + M`. The audit derives S from size, infers M from waits and checks creations.
* An independent Python bitmask solver counts valid prefixes and verifies 14,200 solutions, plus boards of size 1, 2, 3, 4 and 8 and a zero task cutoff. The 12-board search implies 10,103,868 candidate tests. At depth three, prefix copies account for 2,784 bytes and 598 of 1,476 tasks reject invalid placements after starting. Those candidates executed. Their descendants were never generated. There is no cancellation path or evidence of scheduler skips.

## Porting priorities

1. Start with N-Queens. Keep prefix extension, validity guards, the depth cutoff, recursion and integer reduction visible in source. The [effect analysis](../../Compiler/EffectAnalysis.cs) rejects recursive summaries. A compact plan needs runtime child instances with parent and branch identities. Pre-expanding millions of candidates is impractical. Track invalid candidates separately from disabled branches, cancellation and failures. Keep one worker budget and allow joins to release capacity or run children.
2. Sort needs bounded buffer views, disjoint write ownership, checked ranges and joins before reusing scratch. The four sorted quarters feed two pair merges and a final merge. A single ordered resource for the entire buffer would serialize independent ranges. Preserve upstream random arithmetic, sizes and cutoffs for matched comparisons. Any library sort or bitmask search would be a different algorithm.
3. SparseLU adds block aliasing and fill-in, Strassen adds recursive temporary matrices and numerical checks, and Floorplan adds incumbent-dependent pruning. These were reviewed and deferred. The chosen pair first isolates dynamic search and shared-buffer recursion with exact integer oracles. A single foreign callback around either kernel would conceal the scheduling questions.
