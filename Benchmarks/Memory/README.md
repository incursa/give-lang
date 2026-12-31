# Memory costs of generated .NET libraries

Run from the repository root with the .NET 10 SDK and a POSIX shell.

```sh
sh Benchmarks/Memory/run.sh --check
mkdir -p tmp
sh Benchmarks/Memory/run.sh > tmp/memory.json
DOTNET_PROCESSOR_COUNT=1 sh Benchmarks/Memory/run.sh --check
```

The runner builds the real [library compiler](../../Experiments/Library/), compiles [nine exports](Memory.msf) to MemoryRules.dll and references that DLL and Monad.Runtime.dll from a Release C# consumer. It uses an empty local package feed, one build job and temporary build directories. The check mode runs every case once plus the safety and lifetime probes. Only measurement mode fills timing arrays.

All inputs and programs here are original synthetic fixtures. The uint32 kernel follows the team's comparison specification. SHA-256 uses the installed .NET BCL. No upstream benchmark, corpus, third-party source or binary is redistributed. No disk or network I/O is in the timed workloads.

## A · Matched work and representation probes

[The kernels](Kernels.cs) isolate two boxed arguments, the extra object array, completed task results outside the small integer cache, delegate captures and memory traversal. On the 9b6188d baseline, the synchronous [typed frame](../../Experiments/Library/Cil.cs) stores typed fields and completion flags in a value-type local. The [async emitter](../../Experiments/Library/Cil.Async.cs) builds an argument array. [AsyncFrame](../../Experiments/Runtime/AsyncFrame.cs) memoizes demanded slots as lazy tasks with object results. An untaken branch saves provider work but can still have invocation and selection costs.

Pair computes two independent xorshift32 chains with seeds 123456789 and 987654321 and adds modulo 2³². Each round applies XOR with the current word shifted left 13, unsigned right 17, then left 5, wrapping after each update. At 0, 1, 32 and 8,000,000 rounds per seed, the expected totals are 1111111110, 2963372350, 2508871262 and 2918781402. All variants execute the same non-inlined CPU body. The .msf code supplies the two calls and addition. C# supplies the loop. Reads here complete inline. The main trials allow one worker. The separate adaptive probe below can fork.

Exploratory reference run on base 9b6188d, .NET 10.0.10, SDK 10.0.302, macOS Arm64 under concurrent research load. These are batch medians. Remeasure before drawing platform or regression conclusions.

| Pair strategy | ns per pair, 32 rounds | ms per pair, 8M rounds | Managed B per pair |
| --- | ---: | ---: | ---: |
| Direct C# | 38.7 | 24.54 | 0 |
| Pure CIL, cached callback | 39.4 | 24.66 | 0 |
| Pure CIL, fresh captured callback | 43.2 | 24.61 | 88 |
| C# two completed providers, typed locals | 44.6 | 24.58 | 144 |
| Async CIL, same completed providers | 489.3 | 24.68 | 1,952 |

Two boxes cost 48 B and adding an argument array raised that to 88 B. Typed CIL addition allocated 0 B. Returning one completed `Task<int>` cost 72 B and the immediate `ValueTask<int>` control allocated 0 B. One provider consumed twice in Shared cost 1,808 B. Its disabled path cost 1,016 B with no provider call. The typed completed-provider control only handles successful, already available results. A general replacement must preserve once-only shared demand, cross-thread publication, cancellation, joins, failure identity and ordered prerequisites. A small pure CPU operation is a good candidate for typed inline execution. The long chains dwarf this particular dispatch cost.

**Ownership control.** Echo passes 4 KiB, 96 KiB or 1 MiB through an identity callback. Current array validation copies on entry, callback argument, callback return and export return. At 1 MiB that produced 4,194,400 managed B including headers. The host-only private-copy control produced 1,048,600 B by validating once and transferring its private result directly. It omits the arbitrary callback and is applicable only where the compiler can prove uniqueness and absence of aliases. Removing snapshots around an unknown provider is unsafe.

**Retention.** Twelve generated reads pause on one completion gate after computing the same 1 MiB input's length. The caller keeps the source alive. The alternative checks ByteCount at the host while the source is stable and passes just that integer. Forced-GC live heap deltas at the gate were 12,622,024 B and 33,976 B respectively. Both paths admitted twelve reads, passed identical lengths and drained. These are process-wide heap estimates. Reordering a projection across a possible fault, guard or effect requires proof. Last-use release in an async plan must also account for any still-possible consumer and for outstanding borrowers.

**Locality.** Reading the same 4 MiB int array in order or with odd stride 1,025 took 0.339 and 0.395 ms. The latter still visits each element once. The optional [two-writer probe](Sharing.cs) compares two distinct volatile destinations 4 or 128 bytes apart from a 128-byte aligned base. Each worker publishes two million times. Medians were 2.56 and 0.576 ms including barriers. The signal is consistent with false sharing. Core placement, cache sizes and coherence counters are uncontrolled. Prefer local accumulation with occasional publication and measure padding only for frequently updated neighboring state. With fewer than two visible CPUs the probe is omitted.

### Adaptive compiler comparison

The JSON identifies the compiler family as `emitter` and records hashes of the generated DLL, runtime and consumer. With the adaptive CPU runtime present, the main trials use `CpuExecution.Limit(1)` to keep current-thread allocations meaningful. On machines reporting at least two processors [an additional probe](Adaptive.cs) sets the limit to two, warms the cached Pair site separately for each size (64 small calls or four long calls), samples seven batches, then records one untimed trace. Its allocation counter is process-wide to include the other thread. Runtime activity can contribute noise. Check mode verifies both operands start and finish without collecting timing batches. The probe is null on the original compiler or with only one visible processor.

The same benchmark source measured three compiler builds in separate processes on the original machine. The first eight SHA-256 digits of the generated MemoryRules.dll distinguish the builds. The initial adaptive overlay used CpuExecution.cs `cebcf9a7` and Cil.Cpu.cs `fbebd5a5`. The final overlay used `46677fe5` and `117f5e88`, respectively.

| Cached pure Pair | One worker, 32 rounds | Two-worker limit, 32 rounds | One worker, 8M rounds | Two-worker limit, 8M rounds |
| --- | ---: | ---: | ---: | ---: |
| Original 9b6188d, `c3c8e32b` | 39.9 ns, 0 B | — | 24.79 ms, 0 B | — |
| Adaptive reference frame, `955e13de` | 160 ns, 232 B | 153 ns, 232 B | 24.79 ms, 232 B | 12.47 ms, 448 B |
| Adaptive struct frame, `2720e2f3` | 106 ns, 0 B | 103 ns, 0 B | 24.73 ms, 0 B | 12.48 ms, 352 B |

Both adaptive traces showed below-grain execution on one thread at 32 rounds and overlapping intervals on two threads at 8M. The first adaptive emitter bound a heap frame and two operand delegates before deciding to fork. The final emitter uses constrained generic calls on a typed value frame. Only an actual fork copies the frame into a closure. All seven final below-grain batches reported zero managed allocation. Forked samples ranged from 288 to 352 B across the process. These values measure the complete invocation.

Allocation improved while a timing gap remains on short work. Profiling every pair still incurs policy checks and two operand measurements. A follow-up could compare sampling fewer calls against the time taken to recognize a switch from tiny to large inputs. Neither the simple Sum nor the manifest's guarded callback has this eligible binary shape.

## B · Synthetic selective integrity manifest

A 3,145,901-byte fixture consists of the low byte after each successive xorshift32 round starting at 123456789. Read 32 full 96 KiB blocks and a final 173 bytes. Skip zero-based indices congruent to 1 modulo 4. Hash each selected block with SHA-256, substitute one zero byte for each skipped block and hash the ordered 808-byte concatenation. This is a fixed test format for known indices. The complete manifest digest is `1ED0E37A3C24E40280A7B3700E1003BCF2DF6FD485FF09FDB863ACB841ECF39C`.

[The host](Manifest.cs) owns iteration, the in-memory stream, SHA-256, the index policy, buffer lifetime and ordered aggregation. Each generated call chooses the hash or the marker. The direct baseline performs this branch in C#. All four consume the same immutable fixture with one sequential reader. No concurrent writes, prefetch, cancellation or parallel scheduler are needed. The fixture is already resident for every variant. Streaming bounds additional input storage.

| Whole manifest | Median ms | Managed B | Modeled ABI payload copies, B |
| --- | ---: | ---: | ---: |
| Direct C# reusable buffer | 0.884 | 100,200 | 0 |
| CIL materialize all blocks | 1.556 | 8,666,232 | 5,507,011 |
| CIL stream byte arrays | 1.340 | 5,611,280 | 5,507,011 |
| CIL stream by scoped index | 0.886 | 104,192 | 1,641 |

The manifest table uses the original 9b6188d build. All hosts copy 3,145,901 B from the memory stream. Streaming byte arrays additionally copy 173 B for the exact-size tail. The ABI model counts 33 marker arguments, eight marker returns and two copies of 25 32-byte digests. The byte-array exports additionally copy all input on entry and 2,359,469 selected bytes into the callback. These counts derive from the emitter and validated call sizes. They exclude headers, hash internals, GC relocation and cache traffic.

The indexed export accepts an integer. A private owner exposes only a synchronous resolver that hashes the valid prefix of its current block. No buffer crosses the callback boundary. Each index is valid during one call and revoked in a finally block even on failure. The owner rejects overlapping reads and stale keys. This works because one invocation owns the window, the resolver never escapes and the block cannot change before return. It is unsuitable for overlapping borrowers without additional ownership. For a future bounded pipeline, give each admitted block a distinct lease, bound total bytes, stop admission when full, and reclaim only after every consumer and provider cleanup settles. An index alone grants no lifetime or cross-session guarantee. Existing mutable-array interop still needs snapshots.

## Evidence and limits

[Checks](Checks.cs) exercise input, provider and output mutation, invalid data even on a skipped path, resolver failures, empty and partial blocks, provider multiplicity via trace, both reads pending before release and pre-canceled admission. An independent concatenation and fixed Python hashlib digests check every manifest. Scratch mutants that kept a failed key alive or hashed the entire stale tail both failed these checks.

[The runner](Program.cs) disables tiering, verifies each variant, warms one batch and records seven batches in alternating directions. Each trial is single-threaded. The separate two-writer probe uses two dedicated threads and one untimed pair of batches. The JSON records raw Stopwatch ticks and frequency, process CPU in 100 ns units, generation collection deltas, current-thread allocated bytes, per-operation medians, checksums, environment and DLL hashes. Throughput in operations/s is iterations × hz / elapsedTicks. Nanosecond fields are batch averages including loop and delegate overhead. Check mode retains planned iteration counts with no timed samples. Calls and skips count expected callback occurrences per operation, checked outside timing. The B checksum consumes the first byte after verifying all 32 bytes. Copy counts cover array payload only. A missing peak working set is null on platforms reporting zero. GC and timing may vary with earlier trials and system load. There is no affinity control, process isolation per variant or hardware-counter attribution.
