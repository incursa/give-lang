# What the Queens pair test costs

The `--check` mode accepts a zero-tick interval because tiny searches can finish within a single clock quantum. The benchmark still requires positive durations. Work, participant and counter checks apply to both modes.

Run in sequence from the repository root with Python 3.10+ and the .NET 10 SDK. The timing commands use CoreCLR JIT diagnostics. No download or native build is needed.

```sh
python3 Benchmarks/QueensProfile/run.py --check
python3 Benchmarks/QueensProfile/run.py
python3 Benchmarks/QueensProfile/run.py --workers 2 --batches 2
```

The [driver](run.py) compiles in Release with two build jobs. It reads the [original host](../Queens/Program.cs) and extracts the declarations following the CLI into `tmp/queens-profile/Traversal.g.cs`. The original generic search stays intact. Two copies change the class name and delete specific counter increments. The driver requires exactly one increment site per counter. Use the driver to generate this input before building the project. The build targets compile the same [Queens manifest](../Queens/Rules/Queens.msproj.json) and [source](../Queens/Rules/Queens.msf) as the application. Neither the shared compiler nor the application is modified.

| Variant | Pair test | Placement decision |
|---|---|---|
| original | C# compares the right column with the left and its two diagonal offsets | Original C# |
| bridge | Original C# pair test | Generated `Decide` |
| delta | C# subtracts the two columns and tests that integer against zero and both offsets | C# integer subtraction and early returns |
| cil | Generated `Attacks` using column difference | Generated `Decide` |

The [delta control](Program.cs) matches the integer signatures, branch order and aggressive inlining hint of the compact emitter. All four traverse byte arrays, try every column, scan all row pairs in BOTS order until the first conflict and queue the same three-row prefixes. The C# host calls `CollectionExecution.Map` once and sums the results. The generated plans contain only the two rules. No automatic parallelization of the traversal is measured.

## Measurement and checks

**A only.** The stopwatch covers an entire warm search, from an empty board through traversal, copying, Map, join and reduction. It excludes process startup, diagnostics, result checking and JSON. This differs from the fresh-process [Queens comparison](../Queens/README.md). Each process warms all 12 configurations, then runs four measured rounds by default. Pairs of rounds use a shuffled order and its reverse. Fresh processes change the seed and JIT compilation order. Tiering is off. The processor count and Map budget match the requested worker limit. No affinity or background-load control is applied.

- **all** records pair tests, candidates and rejections. **placement** drops only the pair increment. **none** drops all three. All variants retain the solution and frontier counts and report participating threads. A zero for a disabled counter means unmeasured work. Removing increments also changes code layout and register allocation. Differences are not standalone prices for an increment.
- Every run checks the solution count and the ordered vector of solutions per prefix. A separate Python bitmask search verifies that vector. The existing [work oracle](../Queens/compare.py) predicts measured counters. N=12 requires 14,200 solutions at 756 prefixes, 10,103,868 candidate placements, 9,247,680 rejections and 284,436,724 pair tests. Invalid candidates execute before pruning.
- The check pass exercises boards of size 1, 2, 3, 4, 8 and 12, including empty frontiers and unsatisfiable inputs. It also checks 1,584 pair triples and 624 decision inputs. Rule IL bytes, generated DLL hashes, raw ticks and run order are retained. Separate N=8 runs capture disassembly for `Visit` and `Conflict`. The ARM64 loop excerpt in the JSON is a convenience for this JIT shape. Use the raw listing when code generation changes.

Reports are under [tmp/queens-profile](../../tmp/queens-profile/) in `checks.json`, `profile-1.json`, `profile-2.json`, `jit-1.txt` and `jit-2.txt`. Repeating a command replaces its own report. See the [BOTS attribution](../BOTS/README.md) for the reference algorithm. No upstream C code is included or timed here.

## Exploratory results

Median milliseconds on a shared Apple M4 Pro, macOS 27.2.1 ARM64, .NET 10.0.10. The commands above yielded 12 measured searches per one-worker cell and eight per two-worker cell. All 300 profiling searches including warmups and 144 separate correctness searches passed. Every N=12 run used the requested number of participants.

| Workers | Counters | Original C# | Bridge | Delta C# | Compact CIL |
|---:|---|---:|---:|---:|---:|
| 1 | all | 188.432 | 187.923 | 208.740 | 210.118 |
| 1 | placement | 176.196 | 178.218 | 202.354 | 204.960 |
| 1 | none | 175.014 | 175.542 | 200.336 | 200.980 |
| 2 | all | 110.712 | 116.137 | 134.899 | 148.365 |
| 2 | placement | 115.150 | 113.536 | 125.194 | 128.501 |
| 2 | none | 109.141 | 110.180 | 128.209 | 121.236 |

The single-worker comparison locates most of the observed difference in **how the pair test is expressed**. Replacing only the placement rule changed the full-counter median by 0.509 ms. The delta C# and compact CIL medians differed by 1.378 ms. Removing the pair increment changed the original and compact CIL medians by 12.236 and 5.158 ms respectively. With all three increments removed, the delta C# and compact CIL medians differed by 0.644 ms. One early pilot had a slow counter-free original case that did not recur across the final three fresh launches.

The two-worker comparison is noisier. Full-counter compact CIL samples ranged from 118.203 to 151.319 ms and delta C# from 125.033 to 139.040 ms. These observations cannot isolate scheduling or establish a regression threshold.

**Code inspection.** With all counters enabled, the JIT emitted 376 bytes for the original and bridge `Conflict` methods, 360 for delta and 364 for compact CIL. Each had zero ARM64 indirect call sites. The first pair loop in the original and bridge uses a conditional compare (`ccmp`) to combine the first two checks before branching. Both delta variants use `sub/cbz`, `subs/beq` and `adds/beq` after computing row distance. These two loops have identical opcode sequences despite distinct IL and slightly different full-method sizes. This suggests testing equivalent comparison forms before changing the execution scheduler. The counters do not measure branch prediction, hardware cycles or cache pressure.
