# UTS 2.1 on .NET 10

How often should a worker make siblings in an unfinished depth-first search available to an idle peer? Two established UTS inputs stress this choice. T1 has only five children at the root. T3 starts with 2,000 children and reaches depth 1,572.

From the repository root with a .NET 10 SDK and POSIX shell, run

```sh
sh Benchmarks/UTS/run.sh --check
sh Benchmarks/UTS/run.sh --once T3 MonadCil 2 256
sh Benchmarks/UTS/run.sh --repeat 3 > tmp/uts-A.json
python3 Benchmarks/UTS/oracle.py
python3 Benchmarks/UTS/reference.py > tmp/uts-B.json
```

Run the check first to create `tmp/` before redirecting output. Build logs go to stderr. All build products and the optional reference download stay under `tmp/`. The Python checks use the standard library. The last command requires macOS or Linux, Python 3.10+, a C compiler named `cc` and network access on first use. No input files are needed. For a single case, choose `T1|T3 CSharp|MonadCil workers cutoff`. Workers include the caller (1–8). Cutoff zero disables transfers. Positive cutoffs up to 4,130,071 count visits between checks, independent of depth. For repeated launches, use `dotnet tmp/uts-build/bin/UTS/release/UTS.dll --once T3 MonadCil 2 256` after building.

## Inputs and checks

| Upstream case in sample_trees.sh | Nodes | Leaves | Max depth | Additional checksum |
|---|---:|---:|---:|---|
| T1 fixed geometric `-t 1 -a 3 -d 10 -b 4 -r 19` | 4,130,071 | 3,305,118 | 10 | `1b0607dd20722ac1` |
| T3 binomial `-t 0 -b 2000 -q 0.124875 -m 8 -r 42` | 4,112,897 | 3,599,034 | 1,572 | `30cc16e1abec82e3` |

Every measured and warmup traversal checks the three published statistics. The managed implementations also verify the sum modulo 2^64 of the first eight bytes of every state as a big-endian integer. This order-independent fingerprint catches many substitutions that preserve counts. It is a local diagnostic with possible collisions. [oracle.py](oracle.py) independently computes it in reverse sibling order using hashlib, floating-point probabilities and log1p.

A state is the SHA-1 digest of 16 zero bytes followed by a big-endian 32-bit seed at the root. At each edge hash the parent digest followed by the big-endian zero-based child index. Take the low 31 bits of the digest for the draw. There is one digest per visited node including the root. T1 samples the inverse geometric CDF with mean four and caps at 100 children before depth ten. T3 branches eight ways below the root exactly when the draw divided by 2^31 is below 0.124875. The integer threshold gives the same decision for all possible draws.

[Checks.cs](Checks.cs) exercises known hash vectors, the child-index byte order, the depth guard with a throwing provider, the geometric cap and both sides of the binomial threshold. It runs all 20 tree, engine and scheduling combinations with a stall watchdog, checking the drained stacks, bounds, static partitions, single-node batches, throughput and skipped draws. It makes no assumptions about which worker wins a race.

## What runs where

* [Tree.msf](Rules/Tree.msf) defines the child-count decision for every node. The synchronous generated CIL exports have 11 plan nodes for Fixed and 9 for Binomial. They include the guards, cap, root exception and integer probability test. The C# alternative uses the same rules. Both use the same [state representation and SHA-1 kernel](Tree.cs). T1 calls one pure C# function for floating-point inverse CDF evaluation. T3 needs no import.
* [Search.cs](Search.cs) in C# expands the root, assigns its children round-robin, then generates each worker's descendants locally. The host owns all threads, stack storage, steals, completion detection and reduction. The compiler schedules no CPU workers. The generated methods evaluate a fixed graph per visit. No invocation represents the entire recursive tree.
* A worker pops the newest pending node. With a positive cutoff it checks the shared monitor after each batch. Empty workers post steal requests and sleep. An owner with at least two pending nodes transfers the oldest half to one waiting worker under the monitor. Only waiting stacks can receive work. Enqueueing the last worker proves quiescence because all stacks are empty and no transfer can be in flight. On a worker exception the host signals waiters, joins and fails the run.
* Each worker has a hard limit of 16,384 pending nodes, depth 1,572 and 4,130,071 visits. These are guards for the two pinned inputs. Dedicated thread count is workers minus one. There are no per-node CLR tasks, no pre-expanded graph and no pruning. Each handoff moves pending node values with their hash and depth. A transfer of one subtree can generate many more descendants.

## Interpreting the JSON

**A, matched kernels.** [Program.cs](Program.cs) runs one full warmup per case and reverses case order each round. Release builds disable tiered compilation. Each sample times root initialization through final reduction, including thread creation, queue operations, checksumming and joins. The process CPU and precise managed allocation deltas bracket that interval. Collection counts are by generation. Peak working set covers the entire process and is null when the platform reports zero. Allocations exclude native costs. Compare CSharp and MonadCil at equal worker count and cutoff to probe the compiled decision cost. Compare scheduling policies within an engine.

The team entries show worker results, peak stack length, batches, transfers, transferred roots and milliseconds waiting for work. The initial root is credited to worker zero outside the batches. The max/mean node ratio measures final load distribution. Monitor wait time includes wakeup and reacquisition, excludes initial lock contention and is zero for static assignment even when one worker finishes early. The skipped inverse-CDF count is inferred from T1 depth-ten visits, where the guard prevents 3,098,802 calls. T3 has no such operation. Hash and branch counts follow from one of each per node. No cancellations or dropped work are modeled.

**B, whole processes.** [reference.py](reference.py) verifies the pinned archive and flags, compiles unchanged upstream sequential `uts_dfs.c` with its BRG RNG, and runs fresh processes for native C and each managed engine with one worker or two workers at cutoff 256. It discards one warmup and records three launches per case in alternating order. Compare wallNs and cpuSeconds, which include startup, output and exit. Builds and downloads are excluded. Native and managed internal timers have different boundaries. C uses recursive search, its own SHA-1 implementation and no extra checksum. Managed runs include validation and JSON. These are different application implementations. B cannot isolate a compiler or scheduler cost.

If the shared benchmark harness is installed in the checkout, this separate process-level check adds per-launch peak RSS. Run it after the managed build.

```sh
python3 Benchmarks/Harness/run.py --name uts --variant t3-cil-256 --track B \
    --workers 2 --source 9b6188d --input T3 --units 4112897 --unit nodes \
    --expect-json '{"tree":"T3","engine":"MonadCil","workers":2,"cutoff":256,"result":{"nodes":4112897,"leaves":3599034,"depth":1572,"checksum":"30cc16e1abec82e3"}}' \
    --version-cmd 'dotnet --version' --out tmp/uts-harness.json --warmup 1 --repeat 3 \
    -- dotnet tmp/uts-build/bin/UTS/release/UTS.dll --once T3 MonadCil 2 256
```

## Exploratory measurements and next steps

These are three-run wall-time medians in milliseconds under contention on macOS 27.2.1 Arm64 with .NET SDK 10.0.302, .NET 10.0.10 and Apple clang 21.0.0. The isolated checkout was based on 9b6188d. These observations are unsuitable as regression thresholds.

**A. Same managed traversal and SHA-1 kernel**

| Tree and decision | One worker | Two static | Two, every node | Two, every 256 | Two, every 65,536 |
|---|---:|---:|---:|---:|---:|
| T1 C# | 714 | 597 | 407 | 367 | 513 |
| T1 MonadSharp CIL | 704 | 605 | 420 | 389 | 513 |
| T3 C# | 694 | 443 | 394 | 357 | 363 |
| T3 MonadSharp CIL | 689 | 453 | 397 | 363 | 360 |

T1 static workers visited 3,513,379 and 616,692 nodes. T3 split into 2,655,393 and 1,457,504. At 256 visits between checks, the median C# max/mean ratio fell from 1.701 to 1.001 on T1 and from 1.291 to 1.002 on T3. T1 C# required 278 transfers versus 16 on T3. Polling every node raised T1 C# CPU time from 722 to 811 ms. Polling every 65,536 visits gave almost exact final balance but 286 ms of combined worker wait versus 10 ms at 256. Node distribution alone hides idle gaps.

At 256, observed ranges were 360–369 ms (T1 C#), 370–395 ms (T1 CIL), 347–387 ms (T3 C#) and 351–367 ms (T3 CIL). Both variants allocated a median of 7,272 managed bytes on T1 and 781,704 on T3 at that setting. The long T3 path grows the stack arrays. The sample count and common hashing work limit what can be inferred about generated branching overhead.

**B. Complete launches**

| Tree | Upstream C, one | C#, one | CIL branch, one | C#, two | CIL branch, two |
|---|---:|---:|---:|---:|---:|
| T1 | 327 | 777 | 787 | 453 | 441 |
| T3 | 300 | 764 | 762 | 422 | 427 |

The native sequential reference finished first on both trees. Isolate single-block SHA-1 cost, checksumming and process startup before attributing the gap to scheduling. The separate shared harness check measured a median 57,344,000 bytes peak RSS for the two-worker T3 CIL process.

**What the scheduler needs**

* Represent dynamic expansion and reduction with a bounded live frontier. A static 256-slot library graph cannot describe the discovered tasks individually, even for the initial T3 fan-out. Source iteration or recursion, fixed-size state values, floating-point math and a portable hash kernel would let more of the loop move out of the host.
* Separate logical children from physical work. Keep local depth-first expansion cheap and let idle workers request siblings. A variable polling interval based on recent wait and batch cost is worth testing against this fixed sweep. The best interval depends on the shape and the cost of a visit.
* Expose request, transfer, queue, wait and worker activity counters separately. Per-visit tracing would create millions of records. This prototype measures aggregate waits and work, leaving lock contention, precise critical path and tracing overhead unmeasured. A production runtime also needs cooperative cancellation and failure-drain tests for dynamically admitted work.

## Reference and rights

James Dinan and Stephen Olivier, [The Unbalanced Tree-Search benchmark](https://zenodo.org/records/7328332), Zenodo v1, DOI 10.5281/zenodo.7328332. UTS 2.1, archive revision `722e896caa09fcab621312b1aca528c1985cf3c6`, ZIP SHA-256 `f8a6619ec6446b59aadf2f83510102961af64be63d3898c6f0ef5ba115a0d6a6`. The [UTS project](https://sourceforge.net/p/uts-benchmark/wiki/Home/) credits the teams at Maryland, Ohio State, UNC Chapel Hill and the Supercomputing Research Center.

The Zenodo metadata lists BSD-3-Clause. The archive's LICENSE contains the MIT permission notice, copyright 2009 by the UTS contributors listed in AUTHORS. The BRG SHA-1 sources have separate Brian Gladman terms in their headers, including conditions for binary redistribution. The scripts keep the original archive and notices locally. No upstream code, library or binary is redistributed here. The managed implementation uses .NET SHA1.HashData for this benchmark's specified RNG.
