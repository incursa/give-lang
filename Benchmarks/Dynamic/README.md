# Runtime discovery with bounded plans

Can a finite plan participate in an irregular traversal larger than 256 activities? This experiment builds plans on demand and passes the discovered children back to a host queue. All inputs are generated. The only project dependency is [Monad.Computation](../../Experiments/Computation/Plan.cs).

Run both commands from the repository root with .NET 10 and Python 3.10+.

```sh
python3 Benchmarks/Dynamic/run.py --check
python3 Benchmarks/Dynamic/run.py
```

The first command recomputes reference vectors in Python and writes `tmp/dynamic/checks.json`. The second records five hot samples per configuration in `tmp/dynamic/evidence.json`. After either build, run one case directly.

```sh
dotnet tmp/dynamic/build/bin/Dynamic/release/Dynamic.dll --case tree --mode plan --workers 2 --width 32
```

## Two comparisons

**A, matched kernel.** Two independent unsigned 32-bit values start at 123456789 and 987654321. Each round applies XOR with the current value shifted left 13, right 17, then left 5. The host adds the two results modulo 2³². The sweep uses 0, 1, 1,000, 100,000, 1,000,000 and 8,000,000 rounds per seed. At 8 million the two outputs are 2190678960 and 728102442, giving 2918781402. The pair plan is built once outside timing. The same non-inlined C# kernel runs in every mode. Both outputs and their sum are checked on each timed iteration.

**B, complete synthetic traversal.** Start with seed 42, heap path 1 and 20 levels remaining. For each job compute `h` using `64 << ((seed >> 13) & 3)` rounds. If depth remains and the low two bits of `h` are nonzero, admit children with seeds `2h + 1` and `2h + 2` modulo 2³². Their paths are `2p` and `2p + 1`. Add every hash to a checked signed 64-bit total and XOR the products of path and hash as an order-independent check. Python independently walks the tree with arbitrary-precision sums. This includes admission, construction, execution, joining and reduction in the measured region.

| Mode | Work inside the host |
| --- | --- |
| `direct` | One worker, direct pair or scalar depth-first recursion |
| `batch` | Same queue, worker cap and batch join as the planned traversal, using C# directly |
| `plan` | Reuse a validated plan for each encountered width within one traversal |
| `fresh` | Tree only. Rebuild and validate every batch to measure construction cost |

## What the plan describes

[Fragment.cs](Fragment.cs) authors a pure graph with `Plan.Create`. Each tree lane contains an argument, Sample, CanSplit, opposite signed guards on Split and Leaf, and Select. Gather joins the chosen results. A pair lane has just an argument and Sample. The executor uses these disjoint lane layouts, guard IDs and input edges. Only the private producer's operations are supported. No frontend, source program, generated library or arbitrary plan loader participates.

[Work.cs](Work.cs) owns the job types, operation implementations, iteration, pending stack, child identity and wide accumulation. A child becomes eligible only after the batch join. An unchosen arm counts as a skipped activity. An undiscovered child has no scheduled activity. `executed` includes arguments and gathers. Plain C# modes have zero plan counters. With one worker or one lane the map runs inline. Otherwise `Parallel.For` admits at most two concurrent lanes, with no promise of two physical cores. The overlap probe counts live lane bodies separately from timing.

Each fragment uses `6 × width + 1` activities for the tree, so width is limited to 1–42. The default width is 32. Depth is capped at 22, admitted nodes at 100,000 and pending jobs at 1,024 by default (configurable up to 4,096). Capacity and node limits fail before inserting a sibling pair. No partial result is published. The pending bound excludes the current batch. Direct recursion uses its own call stack. The checks cover width 1, partial batches, width 42, exact admission limits and six rejection cases.

## Exploratory observation

A contended Arm64 run on .NET 10.0.10 produced these hot medians in milliseconds. Rerun locally before drawing performance conclusions.

| Work | Direct 1 | Batch 2 | Cached plan 1 | Cached plan 2 | Fresh plan 2 |
| --- | ---: | ---: | ---: | ---: | ---: |
| A, 8 million rounds each | 24.60 | 12.40 | 25.25 | 12.55 | — |
| B, width 32 | 10.82 | 7.53 | 10.92 | 8.06 | 24.58 |

B visited 29,905 jobs, including 14,953 leaves, over 7,211,968 rounds. The total was 64,074,817,646,583 and the fingerprint was 223,685,842,008,141. The cached plan used 11 shapes for 942 batches with 150,467 executed activities, 29,905 skips and 280 peak pending jobs. Fresh construction averaged 91.7 MB of managed allocations per two-worker traversal versus 2.31 MB with reuse. Width 8 required 3,742 joins and took 13.95 ms. The cache removes repeated construction costs, while batch barriers still delay ready descendants. Useful next tests would compare rolling admission with the same work cap and a checked wide fold expressible in the language.

[run.py](run.py) sets the logical processor count to the requested worker cap and disables tiered compilation. Each case starts a fresh process, performs one probe and one warm-up, then records normalized elapsed nanoseconds and process-wide managed allocation deltas. Short pair cases group multiple iterations per sample. Startup, JSON and the independent checks are outside those samples. The shared benchmark harness can check top-level result fields with `--expect-json` and collect `--metrics-key metrics`. Its process time includes startup, probe and warm-up.

The tree and driver are original synthetic research code. The shift constants and seeds follow the project's shared XorShift32 comparison. No upstream benchmark code, datasets or third-party packages are bundled. The finite checks cover pure operations only. Cancellation, effect ordering between invocations, source-level recursion and general plan execution remain outside this prototype.
