# Histogram and automatic contrast

[Contrast.gv](Contrast.gv) accepts unsigned grayscale samples in row order and returns one byte per sample. It counts each intensity, clips the lowest and highest 1% by rank, then stretches the remaining range to 0 through 255 with integer division. It preserves the input when the two levels coincide. No image header, gamma conversion, GPU, worker count or vector intrinsic appears in the program.

For a filter that reads neighboring pixels, see [Gaussian blur and Sobel](../MetalHost/Loops.md#gaussian-blur-and-sobel).

## Run it

Use the checkout root, the .NET 10 SDK and a new working directory. The optional Native AOT step also needs the local native toolchain. Each run creates a new raw output file. Replace the sample frame with up to 1,048,576 bytes of your own data. The shell commands below use a repeating narrow gradient.

```sh
work=$(mktemp -d)
python3 -c 'import sys; open(sys.argv[1],"wb").write(bytes(range(80,144))*16384)' "$work/frame.raw"
./give package --entry Photo.main Experiments/ArrayFusionChecks/Contrast.gv > "$work/contrast.json"
./give publish-arrays "$work/contrast.json" jit "$work/jit"
dotnet "$work/jit/GiveArraysApp.dll" "$work/frame.raw" "$work/adjusted.raw"
./give publish-arrays "$work/contrast.json" aot "$work/aot"
"$work/aot/GiveArraysApp" "$work/frame.raw" "$work/native.raw"
cmp "$work/adjusted.raw" "$work/native.raw"
```

To compare workers in the same process, run the measurement mode on the same input. The default call uses one automatic decision per invocation. A fresh process has no history, so its first call uses a single worker.

```sh
DOTNET_PROCESSOR_COUNT=4 DOTNET_TieredCompilation=0 dotnet "$work/jit/GiveArraysApp.dll" --compare-ranges "$work/frame.raw" "$work/checked.raw" > "$work/times.csv"
cmp "$work/adjusted.raw" "$work/checked.raw"
```

The first 52 rows measure real automatic calls. Each of 24 shuffled rounds then runs automatic and requested degrees 1 through 4. Timed rows contain kind, index, requested degree (0 for automatic) and nanoseconds. Four separate trace rows finish with eight triples of managed thread ID, start tick and end tick. The first four triples cover counting, the others cover mapping. Zero triples indicate unused ranges. Every measured output must match the initial result.

## What the compiler infers

The [analyzer](../Library/ByteTransform.cs) expands verified pure calls and checks data dependencies. The [emitter](../Library/Cil.ByteTransform.cs) produces a standalone DLL for both deployment modes.

1. Each byte updates one element of a private zeroed 256-element integer column. The compiler proves that the read and write use the same key, and that every partial and final sum fits in an integer. The same input can be partitioned into disjoint ranges. Each range allocates its own zeroed array with eight counters per key. Adjacent events with the same key can update different counters. A scalar tail handles up to seven more bytes.
2. Each range sums its eight lanes in blocks of four keys using 128-bit integer vectors and writes one 256-element subtotal. After the counting workers finish, the caller merges those subtotals in range order before the optional weighted reduction and scalar scans. The analyzer propagates bounds through the 256 iterations of each two-integer recurrence. These short dependent scans stay sequential. Their arithmetic must be total before they can move ahead of the output loop.
3. The last loop appends exactly one byte per input byte. Its expression depends only on that byte and stable data. Evaluate it once per present key, then apply the resulting table over disjoint output ranges. A failure is associated with its key. If several keys fail, report the first in input order without publishing a partial result.
4. Generated code validates the extent of each range and each table before using managed interior references. The source supplies byte indices, the table has 256 slots, and only complete groups of eight enter the unrolled loop. The runtime uses the existing [bounded scheduler](README.md#when-a-fused-loop-uses-several-cores). The two passes share a worker count but have separate joins.

[Rare.gv](Rare.gv) counts values and suppresses those that occur fewer than three times. It uses no clipping or rank scans. Both examples use ordinary private arrays and byte appends. The compiler recognizes neither program by name. The CPU transform profile supports a closed pure byte input and output, bounded nonnegative contributions, up to eight proven scalar scans, and a limited set of integer and conditional expressions. It rejects ordered dependencies, arbitrary writes, position-dependent output, unproven scans and catalog overrides. The per-byte updates use scalar indexed loads and stores. The local merge uses portable vector operations. It does not cover convolutions, multi-channel images, GPU dispatch or the general case of indexed writes.

The `give.byte-transform.v1` manifest identifies `Give.Generated.Arrays.Run(byte[][] inputs, out byte[] result)`. Keep the sole input stable until return. Status 0 supplies the new output. Status 1 means overflow, 2 means division by zero, and 5 means invalid input. Failed calls return a null output. The companion `RunScheduled` accepts a degree and an optional 24-element long trace. The scalar-result ABI remains unchanged for existing plans.

## Weighted indexed reductions

[Channels.gv](Channels.gv) reads event codes. The low four bits identify a channel. The high four bits encode a duration of 1 to 16 ticks. For each event the program returns the low byte of the final total for its channel. For example, 17 and 33 add two and three ticks to channel 1, while 2 adds one tick to channel 2. The three output bytes are 5, 5 and 1.

```sh
work=$(mktemp -d)
printf '\021\041\002' > "$work/events.raw"
./give package --entry Events.main Experiments/ArrayFusionChecks/Channels.gv > "$work/events.json"
./give publish-arrays "$work/events.json" jit "$work/jit"
dotnet "$work/jit/GiveArraysApp.dll" "$work/events.raw" "$work/totals.raw"
od -An -tu1 "$work/totals.raw"
```

The compiler sees an update of the form `bins[key(x)] + weight(x)` after expanding ordinary pure calls. It checks all 256 byte values at compilation. Each index must stay within the column, both addresses must agree, and every arithmetic step must succeed. Each contribution must be between 0 and 2,047 inclusive so even 1,048,576 updates to one bin fit. This sufficient bound can reject safe programs. The proof has a shared budget of 512 expression nodes and a depth limit of 32. Updates depending on a position, another counter or a potentially failing computation are outside this optimization.

For each distinct byte present, the generated CPU code adds `frequency(x) * weight(x)` to `bins[key(x)]` once. Even if all keys collide, this takes at most 256 weighted updates after counting. The raw counts still control which output expressions run. A zero contribution must never hide an event or its failure. The final output loop preserves input order. Each worker computes its eight lane addresses before counting and shares one base address per group of eight bytes. A successful map overwrites every output byte before publication.

Look for `indexedReduction.strategy` in `api.json`. The value `count-then-regroup` identifies the extra step. The ordinary unit histogram can skip this step. Both JIT and Native AOT use the same generated assembly. Metal emission declines the new weighted or computed lookup forms. The portable Give package and the checked evaluator are unchanged.

## Why the counters live with the worker

A shared array can have disjoint indices yet place the last counters of one range on the same cache line as the first counters of the next. On an M4 Pro, a gap of 128 bytes between ranges helped inputs that hit those boundary counters repeatedly. Random data still counted slowly with that gap. Wider gaps helped, but the size of the effect varied. Those tests implicate memory layout without isolating a specific hardware mechanism.

The CPU emitter now allocates the active counters inside each range. The only counter writes to shared storage are the compact subtotals, once per range. Each range needs 8 KiB of local counters and 1 KiB for its shared subtotal, up from 4 KiB total. Four ranges use 36 KiB of counter payload, excluding array headers. The worker count and index proof stay independent of the machine's cache geometry. With hardware intrinsics disabled, the same vector operations still produce the required sums.

The [transform checks](transforms.fsx) rotate hot keys across lane boundaries, exercise every group of four counters and compare uneven ranges with a reference. The same checks cover a histogram, a weighted update with collisions and a failing map with hardware intrinsics disabled. Timing is a separate experiment.

## CPU measurements on Apple M4 Pro

These earlier results predate the weighted reduction and lane address changes.

Warm microseconds per complete frame, including fresh output allocation. Each cell is the median of eight process medians of 20 calls, with rotating launch order. JIT tiering was disabled. Give saw four logical processors and chose its own degree in the automatic columns. Rust 1.100.0 used native CPU optimization, ThinLTO and a reused Rayon 1.12 pool. Both used four private counting lanes per range and a lookup table. File I/O, first-use compilation, startup, independent verification and tracing were outside these times.

| Grayscale input | JIT one | AOT one | Rust one | JIT auto | AOT auto | Rust four |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Gradient 128² | 12.00 | 11.56 | 6.34 | 11.50 | 11.57 | 3.92 |
| Gradient 512² | 145.73 | 145.20 | 124.81 | 54.76 | 61.04 | 49.88 |
| Gradient 1024² | 595.51 | 563.76 | 517.33 | 181.09 | 202.05 | 181.80 |
| Noise 1024² | 533.14 | 484.32 | 394.96 | 223.60 | 235.73 | 145.66 |
| Flat 1024² | 489.64 | 458.03 | 418.30 | 171.27 | 181.33 | 158.56 |

For the large gradient, JIT reached 3.29 times its one-worker throughput and Native AOT reached 2.79 times. JIT and four-worker Rust overlap in observed time. All 32 automatic probes per Give target on that frame showed overlapping execution on distinct threads in both passes. The 128² case stayed sequential. Across the same launches a simpler single-counter implementation in Give JIT took 320.51 µs on the large gradient and 200.43 µs on noise. Four lanes and hoisted bounds helped the gradient but lost on noise. Rust also benefited from separate counters on the gradient, moving from 284.55 to 181.80 µs with four workers.

The frames are synthetic. Full byte outputs matched an independent sorted-sample implementation for all five inputs. Run [the fusion checks](README.md#repeat-the-checks) for checked and prepared controls, fault order, invalid inputs, uneven tails, simultaneous callers, and refusal cases. The reported times describe these CPU implementations on this machine. They establish no relative GPU performance.
