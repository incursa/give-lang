# Compile two array loops together

[Scale.gv](Scale.gv) doubles each byte into a private integer array, then sums the array. [Bitset.gv](Bitset.gv) intersects words and counts the set bits. Both are regular Give programs. The compiler makes the fusion decision when generating the DLL. The saved entry package stays executable by the checked runner.

The [JIT policy](../Library/Cil.md#loop-optimization-at-first-use) applies to emitted vector loops and bounded fused workers.

For record streams, see [Group records by a runtime key](Groups.md). It covers four aggregates in one input pass and the checks that allow workers to merge private results.

For byte outputs, see [Combine vectorized CPU loops](CpuFusion.md). It covers same-position calculations, adjacent samples, image rows and when the compiler keeps separate passes.

From the repository root with the .NET 10 SDK, publish the smaller example into a new directory.

```sh
work=$(mktemp -d)
./give package --entry SetOps.main Experiments/ArrayFusionChecks/Scale.gv > "$work/scale.json"
./give build-arrays "$work/scale.json" "$work/scale"
cat "$work/scale/api.json"
```

The report shows one four-byte column, one consumer and `"fused":true`. Try changing `public int main` to `public serial int main` in a copy. Rebuild the package and choose a fresh output directory. The report should now say `completion dependency`. The first loop must finish before the second starts.

For the bitset use the ordinary Give binary library.

```sh
binary=Experiments/TypesBcl/Binary
./give package --entry SetOps.main Experiments/ArrayFusionChecks/Bitset.gv \
  "$binary/BitOperations.gv" "$binary/Endian.gv" "$binary/TypedEndian.gv" \
  "$binary/Reinterpret.gv" > "$work/bits.json"
./give build-arrays "$work/bits.json" "$work/bits"
```

Pass four byte buffers in the order `a0, b0, a1, b1`. Each pair has equal lengths divisible by eight. The result adds the two intersection counts. Each part of a 10 million bit input occupies 625,000 bytes.

## Filter, transform and sum

[Direct.gv](Direct.gv) prices tickets in one ordinary loop with a helper, a booking fee and a `continue`. Its sum has no intermediate column limit. The compiler proves the contribution bound over the full 1 MiB input. Both the CIL exporter and the [Metal loop backend](../MetalHost/Loops.md) use this proof.

[Tickets.gv](Tickets.gv) keeps ages 12 and up, calls a price function for each paying customer and adds the prices. The source has three loops and two temporary arrays. [Signal.gv](Signal.gv) drops a sentinel, extracts six bits, then skips low readings with `continue`. Both programs run as a single streaming pass in the experimental CIL array exporter.

```sh
work=$(mktemp -d)
./give package --entry Admissions.main Experiments/ArrayFusionChecks/Tickets.gv > "$work/tickets.json"
./give publish-arrays "$work/tickets.json" jit "$work/app"
printf '\013\014\015' > "$work/ages"
dotnet "$work/app/GiveArraysApp.dll" "$work/ages"
cat "$work/app/api.json"
```

For ages 11, 12 and 13, expect `0,125`. The first column reports `combined with consumer`. The last lists `masked-widening-sum` under the default catalog. The report describes available code paths. Three bytes take the scalar tail.

Each stage can keep or drop the current element using one comparison. The compiler follows the exact array behind the loop bound and the indexed read. It proves every expression safe even on rejected lanes before evaluating a vector block and masking out rejected contributions. A nonnegative input bound covers checked arithmetic. A full block processes 16 ages. The scalar path can skip pricing entirely on rejection. If the source exceeds 262,133 bytes, a leading filter must count successful appends. The range kernel uses SIMD masks when available. A later filter dropping every value cannot undo an earlier capacity failure.

A second reader, an independently observed count, an explicit completion dependency or a potentially failing sum keeps the relevant buffer. A shifted index, an unsafe map or a predicate that might divide by zero refuses this export. The original Give package remains available. The [pipeline checks](pipelines.fsx) compare several variants with independent calculations, checked and prepared execution, capacity boundaries and hardware intrinsics turned off.

### Earlier single-worker measurements

On an M4 Pro, 256,000 input bytes cycling from 0 to 255 kept 244,000 values and returned 103,822,000. A second input used random values from 0 through 23 and kept 127,724. Times are warmed microseconds for the generated method alone on one thread.

| Input | Runtime | Buffered serial | Fused scalar | Fused SIMD |
| --- | --- | ---: | ---: | ---: |
| Cycling | JIT | 334.27 | 116.71 | 28.96 |
| Cycling | Native AOT | 309.94 | 110.47 | 28.41 |
| Mixed | JIT | 793.98 | 605.70 | 28.45 |
| Mixed | Native AOT | 754.23 | 609.96 | 28.35 |

The serial control binds each intermediate in a separate statement, forcing completion. It allocated 2,000,048 bytes on the cycling input and 1,534,944 on mixed input. Both fused variants reported zero managed bytes during each call. They used the same Give package with empty and default CPU catalogs. The previous exporter refused the filter, so the serial control is a comparison within the new compiler. The launcher measures five calls per process. We took the median of calls two through five, then the median across 12 launches per configuration in balanced order. JIT tiering was off. Results exclude file I/O, process startup and compilation. No Blood implementation was timed for this workload.

## Indexed counts and byte output

[Histogram and automatic contrast](Contrast.md) follows a different dependency pattern. The input is counted in private ranges, all counts merge, two short dependent scans choose the clipping levels, and independent output ranges use the resulting byte table. The same compiler path also handles frequency-based suppression.

## When a fused loop uses several cores

The experimental [range emitter](../Library/Cil.ArrayRanges.cs) can split a complete, pure, single-input byte pipeline ending in a bounded integer sum. Use the same [Tickets.gv](Tickets.gv) or [Signal.gv](Signal.gv) and the usual `Run(inputs, out result)`. No worker count or partition appears in Give. The [planner](../Library/ArrayVectorization.cs) requires single-use stages, no ordered work, a constant seed, a proven total contribution and a vector strategy in the CPU catalog. Other programs keep their existing paths. Scalar tails and machines without the selected SIMD instructions still execute the same calculation.

Each range starts on a 16-byte boundary. Only the last owns the tail. The emitter sums contributions locally, joins the ranges and adds the seed once. For inputs longer than 262,133 bytes with a leading filter, each range also counts the first successful appends. Even values dropped by a second filter count against that first capacity. The join discards the subtotal and returns status 5 with result zero on overflow of that capacity. An unfiltered first column that cannot fit fails before scheduling.

The scheduler measures real invocations. It never reruns an input to compare strategies. It keeps separate decisions for lengths beginning at 32,768, 65,536, 131,072, 262,134 and 524,288 bytes. Smaller inputs and single-processor processes stay sequential.

1. Track starts separately for each length band. A gap over 10 ms sends that call to one worker, without advancing learning or discarding a cached choice. The first call in a new band counts toward warmup. A frequency estimate never changes which operations are legal.
2. Warm up twice on one worker and time three single-worker calls. A previously successful parallel degree from another band can suggest a candidate. Hints stay inside the same generated type and never cross the boundary between ranges that need to count first-column appends and those that do not. Warm up that candidate twice and time it three times. Call 11 normally uses the decision. If the candidate fails to improve on the local serial median by more than 10%, cache one worker.
3. Without a hint, estimate single-worker time at the current length using the serial median per MiB. Below 6 µs, delay trials by another 24 active calls. The full comparison uses six parallel warmups and three rotating samples per degree, capped at four workers. Choose on active call 21 at four workers, or 45 after deferral. Each step up requires a median improvement of more than 10%, including dispatch and join.
4. Races cannot mix trial strategies. A missing required sample leaves the choice open and that caller uses one worker. Learned choices last for the loaded type. A time gap can bypass a choice, but the scheduler does not continuously retune it under load.

The emitted CIL queues at most three outstanding pool helpers per generated type across callers. Each invocation has its own range counter and partial results. The caller also claims ranges, so a delayed worker cannot strand unclaimed work. The caller briefly spins or yields while claimed ranges finish, then parks if needed. The join clears the input, partial results and trace references even when a queued helper has yet to start. This path uses no intermediate value columns. The generated `RunScheduled(inputs, out result, 1, null)` keeps short jobs on one worker. Ordinary five-call `--measure` stays in the initial sequential phase.

For an explicit comparison, use the same file and new output directories from the repository root with the .NET 10 SDK and Native AOT prerequisites.

```sh
work=$(mktemp -d)
./give package --entry Admissions.main Experiments/ArrayFusionChecks/Tickets.gv > "$work/tickets.json"
./give publish-arrays "$work/tickets.json" jit "$work/jit"
./give publish-arrays "$work/tickets.json" aot "$work/aot"
cmp "$work/jit/api.json" "$work/aot/api.json"
python3 -c 'import sys; open(sys.argv[1],"wb").write(bytes(range(256))*1000)' "$work/ages"
DOTNET_TieredCompilation=0 dotnet "$work/jit/GiveArraysApp.dll" --compare-ranges "$work/ages" > "$work/jit.csv"
"$work/aot/GiveArraysApp" --compare-ranges "$work/ages" > "$work/aot.csv"
```

Only a manifest with `scheduling` supports this diagnostic. It deliberately repeats the computation. Each row begins with kind, round, requested degree (0 selects automatic), status and result. The first 52 `auto` rows include startup and calibration. The 48 shuffled rounds of `call` compare automatic with limits 1 through 4. Both kinds end with nanoseconds and calling-thread managed allocation bytes. The 20 separate `trace` rows end with four triples of managed thread ID, start tick and end tick. An unused triple is zero. Overlapping intervals on distinct threads are evidence of concurrent execution. They do not identify physical cores. A range limit never guarantees that many active threads.

### Cross-size learning and helper boundaries

On an M4 Pro, a 515-call test alternated 20 ms gaps and bursts of 80 calls across six lengths. The table shows total time inside the calls in milliseconds, excluding sleeps, input setup, printing and process startup. Each number is the median of eight launches with four logical processors and JIT tiering off. We reversed launch order each round and used separate runs for tracing.

| Runtime | Independent bands | Reuse and cadence |
| --- | ---: | ---: |
| JIT | 33.27 | 29.66 |
| Native AOT | 22.66 | 23.74 |

The traces showed serial work on spaced calls, a shorter trial of an earlier winner on a new length, and reuse after the pause. Deferring startup can shift cost into the first burst. The JIT total for the initial twelve spaced calls dropped from 10.33 to 4.81 ms, then the first 80-call burst rose from 3.50 to 9.10 ms. The mixed result and variation across runs argue against tuning these thresholds further on just this machine.

We also compared fresh processes for each workload. All entries are warm microseconds per call. The first three rows use 256,000 bytes. Bitset uses two 10-million-bit inputs split in half. The bitset kernel remains single-threaded. Each Rust parallel run uses the caller and three persistent helpers with standard-library channels. Give automatic can use up to four workers. Comparing one worker isolates more of the code generation cost.

| Calculation | Give JIT one | AOT one | Rust one | JIT auto | AOT auto | Rust four |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Tickets | 33.18 | 33.13 | 23.04 | 13.45 | 18.66 | 17.05 |
| Camera energy | 33.21 | 33.23 | 19.50 | 13.50 | 20.00 | 15.98 |
| Count LF bytes | 33.15 | 33.17 | 13.32 | 13.64 | 19.97 | 13.89 |
| Bitset intersection | 19.96 | 19.71 | 21.88 | | | |

Each cell uses ten process medians, reversing the shuffled order in pairs. The byte tests take 40 measured calls per process after warmup. The bitset uses five. Rust 1.100.0 used optimization level 3, ThinLTO and native CPU features. For each byte test we show the faster median of two ordinary Rust implementations. On Tickets, filtering before mapping took 170.57 µs on one worker. A single conditional contribution took 23.04 µs. The bitset used a fused Rust iterator over little-endian words with count_ones. Prior Blood results used the original benchmark with an intermediate allocation. Blood was not rerun here.

[Exposure.gv](Exposure.gv) drops missing camera samples, extracts six intensity bits, squares them and totals them. The compiler previously bounded the masked sample at 255. For nonnegative operands, AND cannot exceed the smaller bound. Proving a maximum of 63 bounds each square at 3,969, so even a full legal column fits the signed sum. The unchanged Give package went from 302.19 µs buffered to 92.88 µs fused scalar, 33.21 µs fused SIMD on one worker and 13.50 µs automatic under JIT. AOT measured 290.90, 91.73, 33.23 and 20.00 µs respectively. The buffered and scalar controls use five calls each after an empty warmup. A seven-bit mask retains the possible overflow check. A failing multiplication before AND with zero still disqualifies the map.

[Lines.gv](Lines.gv) counts newline bytes in a log, so this technique can benefit text data. It uses the same independent byte test and sum. Stateful parsing, variable offsets, effects, arbitrary loops and multi-input reductions do not acquire this scheduler automatically.

The checked packages preserved helper identities. The generated GiveArrays.dll files were byte-identical within each of three groups. The tests covered the flat and factored Tickets loops, inline versus helper squaring and another camera wrapper, plus a bitset word operation, count helper and wrapper around both loops. Identical emitted CIL does not guarantee identical native executables or runtime scheduling. Shared columns, ordered work, extra completion roots and possible failures can still force storage or disqualify the fast path.

### Repeated calls on the M4 Pro

This earlier comparison predates cross-size reuse and idle detection. It measures the switch from Parallel.For to a bounded set of helpers.

These warm times are in microseconds. Each cell is the median of eight process medians, with 40 calls per process after dropping eight comparison rounds. We alternated prior and new builds, matched plan and CPU catalog hashes, checked every answer independently and used four logical processors with JIT tiering off. The timer excludes process startup, file I/O and printing. Inputs cycle through byte values up to the first column limit. Larger tests offer one candidate per five positions to stay within capacity.

| Program and bytes | JIT one | JIT prior auto | JIT new auto | AOT one | AOT prior auto | AOT new auto |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Tickets 4,096 | 0.54 | 0.54 | 0.54 | 0.54 | 0.52 | 0.52 |
| Tickets 32,768 | 4.25 | 2.98 | 4.25 | 4.27 | 2.92 | 4.27 |
| Tickets 65,536 | 8.50 | 4.51 | 3.36 | 8.61 | 5.25 | 4.58 |
| Tickets 131,072 | 17.04 | 8.66 | 7.59 | 18.54 | 9.38 | 9.57 |
| Tickets 256,000 | 33.20 | 15.71 | 13.26 | 33.25 | 20.66 | 18.69 |
| Tickets 524,288 | 65.65 | 37.02 | 34.78 | 63.72 | 35.58 | 35.05 |
| Tickets 1,048,576 | 123.12 | 54.99 | 54.10 | 121.08 | 53.81 | 53.35 |
| Signal 4,096 | 0.58 | 0.58 | 0.58 | 0.58 | 0.58 | 0.58 |
| Signal 32,768 | 4.62 | 3.14 | 4.62 | 4.67 | 3.23 | 4.67 |
| Signal 65,536 | 9.29 | 4.95 | 3.61 | 9.41 | 5.71 | 5.04 |
| Signal 131,072 | 18.54 | 9.13 | 8.38 | 20.24 | 10.03 | 9.00 |
| Signal 256,000 | 36.09 | 15.15 | 14.18 | 35.93 | 22.18 | 21.08 |
| Signal 524,288 | 77.89 | 41.43 | 40.47 | 75.75 | 40.30 | 39.72 |
| Signal 1,048,576 | 147.87 | 62.08 | 61.27 | 146.07 | 60.77 | 60.41 |

For Tickets at 256,000 bytes, the first 52 automatic calls including first-use compilation went from 11.16 to 4.27 ms on JIT and 1.29 to 0.74 ms on Native AOT. The first parallel call went from 6.68 to 1.44 ms on JIT and 85.56 to 60.12 µs on AOT. Calling-thread allocation per warm automatic call fell from 1,972 to 120 bytes on JIT and 1,984 to 120 bytes on AOT. This excludes allocations on helper threads. All 32 separate automatic probes on each new build showed overlapping ranges on distinct threads.

Starting the pool on call six instead of nine raised the first eight JIT calls from 2.54 to 3.74 ms in that test. At 32 KiB the cutoff avoided pool startup but gave up warm throughput on both programs. At one MiB automatic chose four in all new runs, although forcing three was faster on this machine. Three samples can miss the best degree. Check sustained small jobs, mixed lengths in one band and changing machine load before generalizing the cutoff.

## What can be compiled

This experimental CIL profile accepts a single pure entry with one to eight `bytes` inputs and an `int` output. The generated `GiveArrays.dll` exposes `Give.Generated.Arrays.Run(byte[][] inputs, out int result)`. Keep each input buffer stable through return. Only status 0 supplies a result. Other statuses clear the result and report overflow (1), division by zero (2), contract (4) or invalid input including capacity (5). The normal one MiB byte limit and the private column capacity including header still apply after fusion. This direct call has no host callbacks, cancellation or runner quotas.

- The [analysis](../Library/ArrayLoops.cs) follows values through calls, tracks consumers and checks element bounds. It accepts selected forward append loops over bytes or whole words followed by a sum. A single-use, total map and sum can share a pass. Multiple consumers, ordered completion and possible reduction failures keep a buffer. A failed proof outside these supported cases gives GV3010 before publication. Use the regular package runner for other programs.
- The [word reader](../Library/ArrayLoops.Words.cs) checks the current Give library's byte assembly, sign handling, preconditions and endian choice structurally. A different implementation can fall outside this subset.
- The [bit reduction](../Library/PopCountLowering.cs) checks a fixed iteration range and proves which bit positions of an invariant word occur exactly once. A subset becomes a mask. The compiler checks an added seed for overflow. Scalar CIL uses the runtime population count operation and scalar WebAssembly uses `i64.popcnt`. An unsupported scalar pattern retains its loop. The array exporter currently targets CIL only.
- The [emitter](../Library/Cil.Arrays.cs) emits the entire computation directly. A fused loop requires no private array. Eligible streams can also use [several workers](#when-a-fused-loop-uses-several-cores). The [vector emitter](../Library/Cil.ArrayVectors.cs) adds guarded blocks and keeps a scalar remainder.

## How Give chooses vector code

The [planner](../Library/ArrayVectorization.cs) qualifies a loop before consulting target costs. The map must be total, the consumer must be a single forward sum and the maximum regrouped subtotal must fit the widened lanes. A shared or ordered column, possible arithmetic failure or unsupported expression stays scalar. The original length, contract and capacity checks run before the vector loads.

- For word sets, a 128-bit block holds two 64-bit words. Give combines matching words and counts the selected bits in each byte. The Arm64 AdvSimd path uses byte population count. Other paths look up the two four-bit halves of each byte. Masking each index to 0 through 15 lets the x64 SSSE3 path use a byte shuffle directly. Each group contributes at most 64 per byte. Summing absolute differences against zero gives two subtotals of at most 512 each. The portable path widens and adds the counts in stages. Both accumulate into 32-bit lanes.
- For byte maps, Give widens sixteen bytes into four groups of four unsigned 32-bit lanes before doing arithmetic. It adds the seed once after reducing the lanes.
- The last incomplete block uses the original scalar loop. Both paths share the same verified input buffers. Worker selection is a separate decision after vector planning.

## CPU catalog

The compiler reads [give.cpu.json](../Library/give.cpu.json) beside the application at emission time. Its entries describe target families and tuning budgets. The compiler can emit several paths into the same DLL. On non-AOT CIL, the .NET JIT can resolve the hardware guards on the machine running the program. Only the length check and compatible paths need to remain. Moving a DLL requires no catalog file. Changes to the catalog take effect on the next build. Native AOT compiles the same guarded code at publication. Wasm array deployment remains outside this profile.

The first eligible target wins. Version `give.cpu.v1` allows one entry per architecture, up to three entries. Each must include `vector128`. Arm64 can add `advsimd` and x64 can add `ssse3`. With `any`, Give emits portable vector operations guarded by hardware acceleration. Word paths also require little-endian execution.

| Field | Allowed values |
| --- | --- |
| `architecture` | `arm64`, `x64` or `any` |
| `minimumBytes` | A multiple of 16 from 16 to 1,048,576, at least one complete group |
| `wordVectors` | 1, 2, 4 or 8 vectors per group of words |
| `maxElementNodes` | 1 through 32 operations and leaves in the expanded element expression |

To isolate vectorization, keep the package fixed and supply an empty target list.

```sh
printf '%s\n' '{"schema":"give.cpu.v1","targets":[]}' > "$work/scalar.json"
./give build-arrays "$work/bits.json" "$work/scalar" --cpu-catalog "$work/scalar.json"
cat "$work/scalar/api.json"
```

The plan hash must match the first build. The array stays fused and `vectorPaths` is empty. Compare `cpuCatalogSha256`, `scalarReason` and the eligible paths in both reports. A path in the report shows what was emitted. Disassembly or runtime checks establish what ran. A missing default file gives scalar code. An explicit missing file, malformed catalog, contradictory features or unknown fields fail before publication.

## Publish an array program for JIT or Native AOT

Use the `bits.json` package created above. The publisher accepts the same optional `--cpu-catalog FILE` after the new destination. Both versions use the same [file launcher](../ArrayHost/Program.fs) and generated Give method. Native publication needs the .NET 10 SDK's local AOT packs and platform linker. The macOS SDK may also require OpenSSL and Brotli libraries at link time. The publisher searches the usual Homebrew locations and the native project asks the linker to drop unused libraries.

```sh
./give publish-arrays "$work/bits.json" jit "$work/jit"
./give publish-arrays "$work/bits.json" aot "$work/aot"
cmp "$work/jit/api.json" "$work/aot/api.json"
python3 -c 'import sys; open(sys.argv[1], "wb").write(bytes([255]) * 72)' "$work/ones"
: > "$work/empty"
dotnet "$work/jit/GiveArraysApp.dll" "$work/ones" "$work/ones" "$work/empty" "$work/empty"
"$work/aot/GiveArraysApp" "$work/ones" "$work/ones" "$work/empty" "$work/empty"
python3 -IB Experiments/ArrayFusionChecks/published.py bitset "$work/jit" "$work/aot"
```

Both commands print `0,576`. The first field is the status. Supply one raw file per byte input in parameter order. The launcher reads at most one MiB per file before the call. A file or command error writes a diagnostic to stderr and exits 2. A completed Give call returns its status and result on stdout and exits 0, including a Give failure such as `4,0`. The AOT executable runs directly without the Give compiler, the catalog, a separate kernel DLL or a dotnet invocation.

For timing, add `--measure` before the files. This explicitly runs one untimed empty-buffer call and then five measured calls over the same buffers. Each output line gives status, result, elapsed nanoseconds and current-thread allocation bytes. File reads, process startup and formatting stay outside the timer. Set `DOTNET_TieredCompilation=0` on the JIT process for an optimized first compilation. Native AOT generates machine code ahead of execution. A matching manifest identifies the input package, CPU catalog and generated CIL. Inspect each executable separately to confirm which vector operations survived.

Use `published.py scale` with a pair of published `Scale.gv` programs for the independent byte-sum checks. The [publication tests](published.py) exercise the vector threshold and tails, file diagnostics, maximum sizes and both orders of competing length and capacity failures.

## Repeat the checks

After building the Library tool in Release, run `sh Experiments/ArrayFusionChecks/check.sh` from the repository root with the .NET 10 SDK and Node. Use .NET 10 for both the compiler and F# Interactive. The image comparisons include the versions of referenced framework assemblies. The script uses a fresh temporary directory and removes it on exit.

The checks compare emitted code with checked and prepared execution and independently calculated answers. They include ordinary and ordered arrays, repeated consumers, failure paths, mismatched lengths, invalid offsets, a different calculation that mixes byte orders, and an unnamed bit counting loop. The scalar checks cover forward, reverse, from-end, strided, permuted, repeated and invalid positions and a seed near overflow on CIL and WebAssembly. A duplicate on the final visit or a checked overflow inside the index must keep the original loop. The array compiler refuses those nested loops before publication. The scalar checks also verify which fault comes first when adding a set bit can overflow before an invalid read.

[Vector checks](vectors.fsx) cover all tails, thresholds, aliased inputs, maximum capacities, failing checks in both input pairs and high subtotals. They compare eight catalogs with hardware intrinsics enabled and disabled. The x64-only and Arm64-only builds must work even on hosts that lack the requested instructions. The three-target catalog checks priority order and a portable fallback down to one complete vector.

### Check the same CIL under the JIT and Native AOT

Run the [portability check](Portability/Test-CpuPortability.ps1) from PowerShell with the .NET 10 runtime, a matching targeting pack and the native toolchain for the selected runtime identifier. Use a serviced SDK with current Native AOT packs.

```powershell
dotnet build Experiments/Library -c Release
./Experiments/ArrayFusionChecks/Portability/Test-CpuPortability.ps1
```

[Packet.gv](Portability/Packet.gv) combines a mixed-endian comparison of every third bit with a filtered byte sum. The [test host](Portability/Program.cs) calls the generated method directly and checks each result against individual byte reads. It exercises vector boundaries, aliased buffers, the last valid sum, the first overflow and input failures. It also checks that a failure clears the output.

The script uses one package for the default catalog and a catalog containing only an incompatible instruction set. For each catalog it compares the CIL hashes with and without build-time hardware intrinsics. It runs that kernel under the JIT, repeats with `DOTNET_EnableHWIntrinsic=0` and links the same kernel into a Native AOT executable using the SDK's target baseline. The incompatible catalog exercises scalar fallback in the native executable. A host that skips an unsupported instruction set provides no execution evidence for that instruction set.

Use `-JitOnly` to run the managed checks without a native linker. To compare another installed .NET 10 process architecture, supply `-OtherDotNet`. To publish for another architecture the machine can execute, pass `-NativeRid`. For example, on Windows x64 with the x86 runtime and build tools installed, run the following command.

```powershell
$x86 = Join-Path ${env:ProgramFiles(x86)} 'dotnet/dotnet.exe'
./Experiments/ArrayFusionChecks/Portability/Test-CpuPortability.ps1 -OtherDotNet $x86 -NativeRid win-x86
```
