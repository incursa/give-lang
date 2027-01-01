# Split loops across GPU threads

One Give call can use many Metal threads. Try [Direct.gv](../ArrayFusionChecks/Direct.gv), which skips children under 12, prices the other tickets through a helper and adds a single booking fee. It contains no device annotations. From the checkout root on an Apple silicon Mac with .NET 10 and the Xcode command line tools, run the following commands.

```sh
work=$(mktemp -d)
printf '\013\014\015' > "$work/ages"
examples=Experiments/ArrayFusionChecks
./Experiments/MetalHost/device explain --bytes "$examples/Direct.gv"
./Experiments/MetalHost/device compare --bytes "$examples/Direct.gv" "$work/ages"
./Experiments/MetalHost/device explain --bytes "$examples/Contrast.gv"
```

For a two-pass image example, see [Gaussian blur and Sobel](#gaussian-blur-and-sobel). A [four-stage signal pipeline](#keeping-a-chain-on-one-device) shows how intermediate buffers can be reused. Give can also [run independent fields together](#run-independent-fields-together) on CPU and GPU. For multiple inputs, shared values and joins, see [Schedule a dependency graph](#schedule-a-dependency-graph).

The three ages are 11, 12 and 13. The paying customers cost 61 and 64. Add 7 once to get `0,132` (success and result). The last command explains which loops in [Contrast.gv](../ArrayFusionChecks/Contrast.gv) can split and which two scans must stay sequential.

See [automatic placement](#automatic-placement) for a sequence of files. Use `msl` in place of `explain` to inspect the generated Metal source. Neither command dispatches work. Use `cpu`, `gpu`, `auto` or `bench` in place of `compare` to run the same input with a different policy. A successful image transform returns status zero and the full base64 output. A failed transform returns the status and an empty field. A failed integer reduction returns the status and zero.

## What Give infers

The compiler loads one Give source with a single pure public entry taking bytes and returning an integer or bytes. It checks an adjacent Give project when present. Inputs are raw files up to 1,048,576 bytes. The [loop emitter](../Library/MetalLoops.cs) consumes the same bound package as the CIL exporter. It never looks for a particular program, helper name or file path.

* [ArrayLoops](../Library/ArrayLoops.cs) expands calls, tracks the loop bound and proves each contribution safe. The [shared check](../Library/ArrayVectorization.cs) requires a complete independent stream and bounded sum. A direct sum can use the full input. For [Signal.gv](../ArrayFusionChecks/Signal.gv), the first filter can fill an integer column even when the next filter drops every value. Metal keeps the first count, enforces its 262,133 element limit and discards the partial sum on failure.
* The [byte transform analysis](../Library/ByteTransform.cs) recognizes a private histogram followed by bounded scans and a pointwise output. The GPU counts in private groups, merges the 256 bins, evaluates the dependent scans in order, computes the mapping for present values, then maps disjoint pixels concurrently. Multiple failures resolve to the earliest failing input position.
* The [Metal bridge](Bridge.m) dispatches up to 256 groups of 256 threads. Threads stride over the rest of the input. Separate ordered passes in one command buffer join partial results before use. The final result becomes visible only after completion.

This experimental route recognizes whole pipelines with these dependencies. It cannot yet extract arbitrary regions of a larger effectful program. Explicit ordering between loops, an observable intermediate array, an unproved bound or an unknown recurrence can prevent a split. The regular CPU array compiler has its own supported subset. Programs outside both profiles receive a diagnostic. The [CSV route](README.md) still runs one complete scalar entry per GPU thread.

## Automatic placement

Run `./Experiments/MetalHost/device auto --bytes SOURCE.gv INPUT [INPUT ...]` to process a sequence of raw files. Each input produces one line on stdout, in order. Decisions go to stderr. The CPU baseline is always available within the supported array profile. A single invocation with one file runs on CPU without opening the Metal bridge.

Try the same [two-pass sensor smoother](../ArrayFusionChecks/Smooth.gv) on a mixture of sizes. This shell example discards the base64 output. Remove the redirection to see the results.

```sh
work=$(mktemp -d)
python3 -c 'import random,sys,pathlib; p=pathlib.Path(sys.argv[1]); data=random.Random(123).randbytes(1048576); (p/"large").write_bytes(data); (p/"small").write_bytes(data[:16384])' "$work"
set --
for i in $(seq 1 72); do set -- "$@" "$work/small" "$work/large"; done
./Experiments/MetalHost/device auto --bytes Experiments/ArrayFusionChecks/Smooth.gv "$@" > /dev/null
```

The [placement policy](LoopPlacement.cs) lives in the byte-loop host. It consumes the verified package after binding. It never edits the model or inserts a device annotation. The CPU compiles once and still chooses its own worker count. Give generates Metal code lazily for a qualifying stream. Each process owns its device sessions. Up to four repeated byte lengths can have independent histories. Only [completed comparisons](#remembering-comparisons) can influence a later process. Other lengths stay on CPU. File sizes estimate remaining uses. The actual captured buffer determines dispatch eligibility.

When there is no usable measurement for this program at the [requested or a nearby size](#using-nearby-input-sizes), Give uses the following steps.

1. Start on CPU. Look at the median of the last seven successful calls after 24 successes. For medians of 10 ms or more, allow an earlier check after seven successes. Failed Give calls do not train the policy.
2. Skip a cold trial when too few similar files remain or when even a twofold speedup would fail to cover the estimated startup cost. The first estimate is 50 ms, a heuristic from the local Mac. An actual setup replaces that estimate. No time limit or speed guarantee follows from it.
3. Check the first Metal result and seven paired measurements against the CPU for identical captured inputs. Compare the entire output. Count staging, dispatch, synchronization and readback in Metal time. Keep the CPU answer during trials. Require at least five wins, a median over 10% faster and enough estimated savings to recover setup and trial costs.
4. Normally recheck after 96 decisions at a measured length if enough calls remain. After two consecutive trials where the GPU lost every pair and had a slower median, wait 96 to 1,536 calls. The delay targets a probe cost of about 5% of CPU work, based on the last trial. A sustained CPU slowdown over 50% can end the extended wait early. A slower GPU can lose the next window. The summary reports the number of answers supplied by each device. Checked trials are extra comparisons on the CPU-served calls.

This policy applies to the experimental byte-loop command. Existing scalar CSV placement, standalone published assemblies and ordinary Give execution are unchanged. Neither the number of calls in a future process nor a device cost is stored in a Give package.

### Remembering comparisons

Run the same command again in a new process. A line with `history=hit` means Give found comparable timings. The [host cache](PlacementCache.cs) remembers the latest completed pair of CPU and Metal medians, win and sample counts and the cost of setup including the first dispatch. It records the input byte count and timestamp for each observation. Each file includes a target key and the portable package digest. It stores no filenames, input content, results or executable code. A stream that never tried Metal leaves no timing record.

* A previous Metal lead can shorten the trial if at least eight files of that size remain including the current file. The estimated savings after four CPU answers must cover startup and three comparisons. Give checks the first device answer, then requires three wins in three fresh paired measurements, the same 10% margin and enough remaining work to repay the actual cost. Any disagreement stops publication of that answer.
* A previous CPU win or expensive setup can avoid the trial entirely. The host reconsiders after 96 successful CPU calls or when a seven-call median exceeds the previous CPU cost by 50%. The regular in-process checks still apply after a switch. Reading history alone never renews it.
* Both exact and nearby history require the same package bytes, generated CPU image identity, host and emitter builds, bridge digest, Mac model and chip, OS build, .NET version, architecture, processor count, timing frequency, SIMD availability and tiering setting. Device availability and current performance still need live checks. A changed input of the same length always executes afresh.

The default folder on macOS is `~/Library/Caches/Give/placement-v2`. The earlier exact-size cache is left alone. Set `GIVE_PLACEMENT_CACHE=off` to keep measurements in memory only, or set it to an absolute directory to keep a separate `placement-v2` there. The host groups lengths between consecutive powers of two and checks at most three groups per length. Each group holds up to 16 recent measured lengths. There are 256 file slots in total, each limited to 4 KiB with atomic replacement. Collisions and concurrent writers can evict measurements. The full key and model digest must match on read. Samples expire after seven days. Missing, malformed, oversized or future-dated records are ignored. Cache I/O problems leave in-process decisions available.

### Using nearby input sizes

If you process 1 MiB files today and 768 KiB files tomorrow, look for `history=nearby fromBytes=1048576` on stderr. Give can also use a measurement completed earlier in the same batch. An exact match (`history=hit`) always takes priority.

The [estimator](PlacementEstimate.cs) takes the closest measured length on each side within a factor of two. As a first approximation, each device has a fixed per-call cost plus a cost per byte. At half the length, either cost could dominate. Give estimates a range from half the old call time to the full old time. At twice the length the range runs from the old time to twice that time. Startup is a separate cost.

* Try Metal early only if the slow end of its estimated range still beats the fast end of the CPU range by over 10%, the previous measurements met the win rule, and the current batch can pay for startup and comparisons.
* Prefer CPU if even the fastest estimated Metal time cannot clear the margin against the slowest estimated CPU. Reconsider on a sustained slowdown or a long batch.
* When either estimate is inconclusive or neighbors disagree, use the ordinary cold policy. A very small batch can stay entirely on CPU.
* Any new Metal trial still needs a live first comparison and three fresh paired wins at the actual size. Only measurements enter history. A prediction alone cannot become evidence for the next size.

This is a scheduling heuristic. Cache behavior, parallel worker counts and the distribution of input values can all change the actual cost. The estimator does not change the compiler's checks for which loops may split.

### Changing devices during a run

The compiler checks the dependencies and builds the CPU path. Metal emission and setup can wait until the host wants a comparison. The host can change its choice for the next input of a measured size. Each call completes on one path, with both paths checked during a trial. No partial CPU or GPU job migrates while executing.

After a comparison the host normally serves 96 inputs at that size before another paired window. A controlled test in [placement.py](placement.py) delays seven consecutive calls in a simulated bridge, then removes the delay. The same process selects Metal, CPU and Metal again. This tests the policy under changing latency. It does not measure hardware contention.

An application scheduler could consider when work can start as well as how long it takes. For example, a slower device can finish first if the faster device has a queue. An implementation would need to account for current reservations, transfer and synchronization costs, where the bytes already reside, and the effect on other work. The experimental host measures elapsed call times and startup. It has no application-wide view of queued work or latency targets.

### Failure and fallback

A missing bridge or unsupported platform stays on CPU. If a device cannot open or fails before a result is published, disable it for this run. Keep an existing CPU answer or execute the saved pure input on CPU once. A Give failure is an answer. A corrupt status or a trial mismatch stops the command before it publishes that file. Earlier completed files stay published once. An output stream failure never triggers execution again. Between comparisons, the policy trusts a valid device result. Use `compare` for independent verification of every byte on a specific input. Explicit `gpu`, `compare` and `bench` require Metal.

### Whole-process comparison

Median milliseconds for 72 files in three fresh processes per mode on the M4 Pro with .NET 10, four logical processors exposed and tiering disabled. The CPU control used a copy of the same tool without the Metal bridge. Timings include process startup, binding, code generation, training, reading two alternating input files and formatting every result to a null sink. They exclude the checkout build. A separate correctness run verifies the records.

| Program | Bytes per file | CPU only | Automatic | Automatic answers |
|---|---:|---:|---:|---|
| Sensor smoothing | 16,384 | 476 | 479 | 72 CPU |
| Sensor smoothing | 1,048,576 | 2,333 | 965 | 15 CPU, 57 Metal |
| Gaussian blur and Sobel | 1,048,576 | 514 | 523 | 72 CPU |

The sensor example computes two rounded 128-sample moving averages using explicit sums. Its wide generated CPU method was unusually expensive in this experiment. A rolling-sum implementation could change that result. Equal input lengths by themselves do not predict the winner.

### Cost across processes

A separate run on the same M4 Pro used the same 72-file method with three fresh processes per column. Wall times below are medians in milliseconds. Each empty run used a new directory. The next process could read the latest completed measurements. The two CPU-only rows never qualified for a trial, so their directories stayed empty.

| Program | Bytes per file | History disabled | Empty directory | Reused directory |
|---|---:|---:|---:|---:|
| Sensor smoothing | 16,384 | 477 | 479 | 479 |
| Sensor smoothing | 1,048,576 | 960 | 1,004 | 724 |
| Gaussian blur and Sobel | 1,048,576 | 517 | 511 | 511 |

For large smoothing inputs, the first process supplied 15 CPU answers and 57 Metal answers. The later process supplied four CPU answers and 68 Metal answers. Saving the first measurement cost about 45 ms relative to the disabled control, including the first model serialization. Reuse saved about 236 ms relative to that control. These results describe this machine and batch size.

### Cost of changing size

On the same M4 Pro, each timed process ran 72 smoothing calls on two alternating inputs. The last column started with measurements at just the listed prior size. The host had never timed the requested length in that directory. Training ran in a separate process outside the timing. Medians below cover three fresh processes per column, including startup and output formatting.

| Requested size | Prior size | History disabled | Empty directory | Other size only |
|---|---|---:|---:|---:|
| 16 KiB | 1 MiB | 491 ms | 499 ms | 502 ms |
| 512 KiB | 1 MiB | 760 ms | 826 ms | 684 ms |
| 768 KiB | 1 MiB | 874 ms | 934 ms | 733 ms |
| 1 MiB | 512 KiB | 993 ms | 1,071 ms | 776 ms |

All nine nearby trials used four CPU answers and 68 Metal answers. Both controls used 15 CPU answers and 57 Metal answers for those lengths. At 16 KiB all paths used only CPU. These timings apply to this program and hardware. They compare startup and placement costs across processes, not kernel speed.

Run [placement.py](placement.py) with `--cpu-only` to test the relocated baseline without a bridge. Run without flags on a Metal Mac to include real comparisons and isolated fault injection. The latter exercises driver absence, invalid replies, lost dispatch, slowdown and session cleanup. Use `--measure` for raw timings with history disabled and `--measure-history` to compare disabled, empty and reused local history. Use `--measure-sizes` for the size-transfer comparison. Tests use isolated temporary directories.

```sh
python3 -IB Experiments/MetalHost/placement.py --cpu-only
python3 -IB Experiments/MetalHost/placement.py
python3 -IB Experiments/MetalHost/placement.py --measure > "$work/placement.json"
python3 -IB Experiments/MetalHost/placement.py --measure-history > "$work/history.json"
python3 -IB Experiments/MetalHost/placement.py --measure-sizes > "$work/sizes.json"
```

## M4 Pro measurements

Warm microseconds per call on macOS 27.2.1, .NET SDK 10.0.302. CPU auto uses the generated JIT path with up to four workers. Metal call includes staging, dispatch, waiting, and returning the result. Device time is the GPU command buffer interval within that call. It excludes host work. File I/O, compilation, pipeline creation, validation of answers and printing are outside the timings.

| Program and input | CPU 1 worker | CPU auto | Metal call | Device time |
|---|---:|---:|---:|---:|
| Direct, 16 KiB | 2.4 | 2.4 | 135.8 | 20.3 |
| Direct, 1 MiB | 124.4 | 64.5 | 200.1 | 50.3 |
| Signal, 256,000 bytes | 38.4 | 28.5 | 159.3 | 32.2 |
| Contrast, 128 × 128 gradient | 12.8 | 12.0 | 184.9 | 66.8 |
| Contrast, 512 × 512 gradient | 119.3 | 68.3 | 389.9 | 180.5 |
| Contrast, 1024 × 1024 gradient | 505.4 | 187.2 | 433.5 | 200.9 |
| Contrast, 1024 × 1024 noise | 510.5 | 252.6 | 398.4 | 125.1 |
| Rare, 1 MiB | 491.3 | 205.7 | 437.3 | 116.3 |

The automatic CPU path beat the full Metal call in all five trials of each workload. Device time alone sometimes beat CPU time. Input distribution matters even at the same size. The [two-pass experiment](#gaussian-blur-and-sobel) below measures one final readback. These timings do not establish a general placement threshold.

## Reproduce

After building the host through the checkout command above, run the [loop checks](loops.py). The benchmark writes the raw samples to stdout and a summary to stderr.

```sh
python3 -IB Experiments/MetalHost/loops.py
python3 -IB Experiments/MetalHost/loops.py --bench > "$work/samples.json"
```

Each workload runs in five fresh processes with tiering off and four logical processors exposed to .NET. Each process checks the CPU result, warms 52 automatic calls and six calls each for one worker and Metal, then rotates the three paths for 30 rounds, comparing every result. The table reports the median of the five process medians. The gradient cycles through 80 to 143, noise uses seed 1969, and other inputs cycle through 0 to 255.

The independent checks cover empty inputs, partial groups, multiple strides, capacity, error order, failed branches, serial fallback and a helper versus its inlined expression. [check.py](check.py) also tests unavailable and failing drivers, corrupt replies and mismatches. [The CPU suite](../ArrayFusionChecks/check.sh) includes the checked and prepared Give runners, generated code with hardware intrinsics on and off, and forced worker counts.

## Gaussian blur and Sobel

[Edges.gv](../ArrayFusionChecks/Edges.gv) takes one byte per grayscale pixel in row order. It applies a 3 × 3 Gaussian blur with integer weights, rounds to a byte and computes Sobel edges. Edge strength is the sum of the absolute horizontal and vertical derivatives, capped at 255. Each pass writes zero to the border. The width is a Give constant, set to 1024 in the example. No width comes from the filename or an image header.

```sh
work=$(mktemp -d)
edges=Experiments/ArrayFusionChecks/Edges.gv
python3 -c 'import random,sys; open(sys.argv[1],"wb").write(random.Random(314159).randbytes(1024**2))' "$work/frame.raw"
./Experiments/MetalHost/device explain --bytes "$edges"
./Experiments/MetalHost/device compare --bytes "$edges" "$work/frame.raw" > "$work/edges.csv"
./Experiments/MetalHost/device bench --bytes "$edges" "$work/frame.raw" > "$work/edges.json"
```

The [analysis](../Library/Stencil.cs) proves that each output byte reads fixed offsets in the matching immutable input. It checks the zero branches, index arithmetic, signed 16-bit intermediate ranges and final byte range. The compiler derives nine distinct reads in the first pass and eight in the second. It retains the rounding between them. The [CPU emitter](../Library/Cil.Stencil.cs) uses 16-byte vector blocks where available, scalar tails and the existing bounded worker queue. Each range owns its output bytes. All ranges finish before the next pass begins.

The [Metal emitter](../Library/MetalLoops.cs) produces one kernel per pass. One command buffer runs them in order with a private intermediate buffer. The caller supplies the input once and receives only the final result. The benchmark also runs the same kernels as separate calls, returning the intermediate to the host and staging it again. This comparison includes the extra submission, wait, allocation and copies together.

The profile supports one through eight passes over at most 1 MiB. Each loop must append exactly one byte per input position. The compiler accepts a subset of integer expressions with fixed offsets and proved guards. Unsupported bounds, stateful recurrences, wider arithmetic and additional passes can produce GV3010. The checked Give program remains separate from these optimized paths.

### Measurements on Apple M4 Pro

Warm microseconds per call using the same method as above. Input is seeded random grayscale data. Only the width constant and input size vary. For each size both targets run the same source. Each process rotates all four paths for 30 rounds and verifies every output.

| Size | CPU 1 worker | CPU auto | Metal separate calls | Metal one call | Device interval for one call |
|---|---:|---:|---:|---:|---:|
| 128 × 128 | 15.7 | 14.3 | 264.3 | 136.9 | 14.3 |
| 256 × 256 | 36.7 | 24.6 | 262.5 | 144.4 | 21.2 |
| 512 × 512 | 116.0 | 81.6 | 321.1 | 184.0 | 44.5 |
| 1024 × 1024 | 430.2 | 192.6 | 474.6 | 284.7 | 59.4 |

Keeping the intermediate on the GPU reduced the largest call by 40%. The CPU scheduler still won every process median. The GPU interval measures execution between the command buffer timestamps. A caller waiting on a fresh managed result pays the full call cost. These measurements do not establish a threshold for larger frames or for a stream of overlapping calls.

Run the [Mac checks](stencils.py) after building the host. They include independent separable calculations for both passes, a repeated edge filter, a one-dimensional smoothing example, partial rows, odd widths and refusal cases. The [CPU checks](../ArrayFusionChecks/transforms.fsx) use an independent convolution and verify the checked and prepared plans, worker counts, phase ordering and concurrent requests.

```sh
python3 -IB Experiments/MetalHost/stencils.py
python3 -IB Experiments/MetalHost/stencils.py --bench > "$work/trials.json"
```

### Keeping a chain on one device

[Pulse.gv](../ArrayFusionChecks/Pulse.gv) smooths a signal twice, measures changes across a wider interval and smooths again. Each stage reads the previous rounded bytes. A different helper structure or calculation can use the same lowering when every stage satisfies the independence and bounds checks. Explicit ordering, unsafe indexing or an unsupported stage still prevent this lowering.

```sh
work=$(mktemp -d)
pulse=Experiments/ArrayFusionChecks/Pulse.gv
python3 -c 'import random,sys; open(sys.argv[1],"wb").write(random.Random(1).randbytes(1048576))' "$work/signal"
./Experiments/MetalHost/device explain --bytes "$pulse"
./Experiments/MetalHost/device compare --bytes "$pulse" "$work/signal" > "$work/result.csv"
DOTNET_PROCESSOR_COUNT=4 DOTNET_TieredCompilation=0 ./Experiments/MetalHost/device bench --bytes "$pulse" "$work/signal" > "$work/pulse.json"
```

The generated CPU path alternates two private arrays once the first pass completes. Each range finishes before the next phase starts. A recycled destination is cleared because a later phase may leave wider zero borders. The caller's input is never reused as an output. When supplying the optional `RunScheduled` trace, use `12 * max(2, passCount)` long integers for a neighborhood pipeline. This preserves the earlier one- and two-pass trace size. A short trace is refused before work.

Metal uses one command buffer and one ordered compute encoder per stage. Intermediate outputs alternate between at most two private buffers. Every stage writes every position, including zeros at the edges. The final stage writes a shared buffer for the sole readback. The eight-stage ceiling bounds generated code and dispatch count. Each stage also has its own proof budget.

On this M4 Pro the median warm times for 1 MiB were 174 µs for automatic CPU scheduling with four logical processors available, 307 µs with one CPU worker, 270 µs for one Metal submission, and 865 µs for four separate Metal calls. These are medians of three process medians with 30 measured calls per path and tiering disabled. Every path produced identical bytes. The one-worker run is a capacity control. A live workload limiting available CPU capacity could yield a different result.

### Where optimization belongs

The array backend works from dependencies. It recognizes fixed-offset reads from a stable source, independent output positions and bounded arithmetic. The weights, offset set and pixel expression come from the Give program. The same analysis covers a one-dimensional moving average and a change detector that compares samples two positions back and three ahead. The tests vary the width and run the second pass twice to check that names and pipeline order carry no authority.

The [byte transform reader](../Library/ByteTransform.cs) collects addresses while expanding a source-sized byte append loop. Ordinary scalar compilation does not run this analysis. The neighborhood proof visits at most 2,048 expression nodes per pass, including address checks, with a depth limit of 96. These limits bound this analysis only. We have no whole-compiler timing guarantee. The current implementation recognizes specific forms of guards, absolute value and clipping. Equivalent spellings may need a more general normalization step.

For future work, keep ordinary loop and range proofs in the compiler. An optimization that depends on a specific domain identity belongs in an explicitly enabled, versioned package. A package could propose a rewrite only for relevant operations. Give should independently check the preconditions, demand, failure order, rounding, bounds and target requirements, and retain the original path when a proposal cannot be verified. Include the enabled package versions in artifact identity and bound their compile cost. This is a design direction. There is no extension loader today.

## Run independent fields together

[Monitor.gv](../ArrayFusionChecks/Monitor.gv) returns one record. Both entries blur an image and find its edges. The second field of `Monitor.main` smooths a signal, detects changes and smooths again. `Monitor.Trend` applies a wider moving average twice. The program has no thread count, device hint or manual fork.

```give
public Report Trend(bytes pixels, bytes samples) {
    var outline = Edges(Blur(pixels));
    var trend = WideSmooth(WideSmooth(samples));
    return Report(outline, trend);
}
```

The [experimental host](PairCommand.cs) makes the device choice at run time.
The saved model describes the dependencies. The host checks that it can
separate the fields, then generates CIL for both CPU calculations. Building
the host on a Mac prepares the [bridge to Metal](Bridge.m). In `auto` mode,
Give generates Metal source for these calculations only when the host
tries the GPU. Metal compiles that source on the machine running the job.
The ordinary application compiler doesn't run this experiment.

From the checkout root, generate a 1024 by 1024 grayscale image and a half-megabyte signal. Run the same entry using each assignment and then let Give choose on a repeated stream.

```sh
work=$(mktemp -d)
example=Experiments/ArrayFusionChecks/Monitor.gv
python3 -c 'import pathlib,random,sys; p=pathlib.Path(sys.argv[1]); (p/"pixels").write_bytes(random.Random(184).randbytes(1048576)); (p/"samples").write_bytes(random.Random(185).randbytes(524288))' "$work"
./Experiments/MetalHost/device explain --pair Monitor.Trend "$example"
./Experiments/MetalHost/device compare --pair Monitor.Trend "$example" "$work/pixels" "$work/samples" > "$work/result.csv"
set --
for i in $(seq 1 72); do set -- "$@" "$work/pixels" "$work/samples"; done
DOTNET_PROCESSOR_COUNT=4 DOTNET_TieredCompilation=0 ./Experiments/MetalHost/device auto --pair Monitor.Trend "$example" "$@" > /dev/null
```

Each output row contains `0` and the two base64 fields in declaration order. Inputs follow parameter order. Each input can contain up to 1 MiB. Replace `compare` with `bench` to emit warm timing samples as JSON, or use `cpu` or `gpu` to request one device. Only `auto` takes multiple pairs. It prints placement decisions on stderr.

[ByteBranch](../Library/ByteBranch.cs) follows dependencies back from each result field to a distinct argument. It reuses the existing per-pass proof and emitters. It requires a pure two-byte-stream entry returning two byte fields with a single record root. Shared computations other than constants, ordered work, guards at the split or a field that needs both inputs prevent this split. The existing proofs still permit supported boundary checks inside each loop. The original computational model remains unchanged.

[The host](PairCommand.cs) times four assignments in rotating order. CPU uses the generated CIL paths in field order, with automatic worker selection within each. Metal submits both fields on separate queues before joining. A mixed assignment submits the GPU work, runs the independent CPU field and waits for the GPU result. Both fields must finish before a record can be returned. `CpuMetal` means the first field runs on CPU. Swapping fields can reverse the label without moving either calculation.

* Each process keeps separate measurements for up to four repeated pairs of lengths. Code is shared across sizes. Pair timings stay local to the process because individual loop histories don't measure interference when both branches run together.
* Short runs, empty inputs, changed file lengths and extra sizes use CPU. With at least 40 matching pairs, Give runs 24 on CPU. It tries Metal if projected remaining CPU time exceeds 100 ms and at least 16 pairs remain. One warm comparison and seven timed comparisons check both outputs byte for byte.
* To switch, the median must beat CPU by more than 5%, at least two thirds of paired trials must win, and the estimated remaining savings must cover setup and comparison costs. Give can reconsider after 96 more requests. A decision applies to later pairs. Work already submitted stays on its original device.
* Automatic mode uses CPU when Metal is absent. A device outage drains outstanding work and completes missing results on CPU. A bad status or byte disagreement during comparison stops the run before publishing that pair. Explicit GPU and comparison requests require a working device.

After building the Release MetalHost and RequestHost projects, run `python3 -IB Experiments/MetalHost/pairs.py`. The checks compare both fields to independent integer calculations, run smaller inputs through the checked and prepared record host, swap fields, vary inputs after calibration, reject dependencies and exercise missing and failing bridges. Use `--cpu-only` without Metal or `--bench` for raw timings.

### Paired measurements on Apple M4 Pro

Times are in microseconds per complete pair. Each cell is the median of three fresh process medians. Each process warms up and then runs 31 comparisons with four logical processors available and tiered compilation disabled. Timing includes dispatch, staging, execution, synchronization and returned arrays. It excludes compilation, file I/O, comparison and encoding.

| Entry and input sizes | CPU both | Metal both | CPU image, Metal signal | Metal image, CPU signal |
|---|---:|---:|---:|---:|
| main, 1 MiB each | 338 | 469 | 356 | 327 |
| Trend, 1 MiB and 512 KiB | 13,283 | 1,057 | 837 | 12,796 |
| Trend, 8 KiB each | 199 | 152 | 163 | 206 |

For the large Trend pair the CPU call interval intersected the reported Metal execution interval in 92 of 93 timed comparisons with the signal on Metal. Median intersection was 276 µs. These are timestamp intervals. They cannot establish CPU utilization throughout the interval. The four-stage signal in main had a much smaller difference and inconsistent winners. The wider average sums 128 samples per position on both devices. A running sum would be a different implementation and could change the result.

A separate automatic run alternated 72 small and 72 large Trend pairs. It kept the small pairs on CPU, measured the four assignments on the large pairs and chose CPU image plus Metal signal for the final 40 large pairs. Of these, 25 had overlapping intervals. Swapping the result fields kept the same work on each device, with overlap in 24 of 40. The two runs took 1.30 s and 1.25 s including process startup, I/O, calibration and encoding. The same runs without the bridge took 1.60 s and 1.59 s. Each ordering has one whole-process observation. The CPU comparison runs two internally scheduled pipelines in sequence. Concurrent CPU pipelines sharing a worker budget remain unmeasured.

## Schedule a dependency graph

Use `--graph` for shared work, intermediate joins or a varying number of inputs and outputs. [Monitor.Inspect](../ArrayFusionChecks/Monitor.gv) processes an image and two signals. It declares the work in ordinary Give.

```give
public Inspection Inspect(bytes pixels, bytes samples, bytes secondary) {
    var shared = Blur(pixels);
    var outline = Edges(shared);
    var preview = Smooth(shared);
    var baseline = WideSmooth(samples);
    var changes = Changes(baseline);
    var trend = WideSmooth(baseline);
    var right = Changes(secondary);
    var strip = Smooth(ConcatBytes(outline, right));
    return Inspection(strip, ConcatBytes(changes, preview), trend);
}
```

Give computes the blur once and shares it between the outline and preview. It also computes the first wide average once. Both the change detector and the second wide average can start as soon as that result arrives. The strip needs neither wide average. Only the final publication needs all three fields.

From the checkout root, use the following to inspect the graph and check one execution on an Apple silicon Mac.

```sh
work=$(mktemp -d)
src=Experiments/ArrayFusionChecks/Monitor.gv
python3 - "$work" <<'PY'
from pathlib import Path
import random, sys
for i, (name, n) in enumerate(zip(("image","primary","secondary"), (524288,524288,131072))):
    (Path(sys.argv[1])/name).write_bytes(random.Random(990+i).randbytes(n))
PY
./Experiments/MetalHost/device explain --graph Monitor.Inspect "$src"
./Experiments/MetalHost/device compare --graph Monitor.Inspect "$src" "$work/image" "$work/primary" "$work/secondary" > "$work/output.csv"
```

The first command prints the input count, each operation's source slots, the number of passes and the result slots. Slots start at zero with the input arguments. The second checks every intermediate against CPU execution and writes a timed execution trace to stderr. Each CSV row contains status zero followed by one base64 value per output field in declaration order. Use `cpu` without Metal, `gpu` for all eligible transforms on Metal or `bench` for 21 timed rounds of each policy as JSON. The CPU baseline visits individual operations in dependency order. Metal can [group GPU operations](#group-gpu-operations) in one submission. CPU transforms can schedule internal workers. Byte concatenation runs on CPU in every mode.

To let Give decide on repeated requests, supply complete input groups in argument order.

```sh
set --
for i in $(seq 1 512); do set -- "$@" "$work/image" "$work/primary" "$work/secondary"; done
DOTNET_PROCESSOR_COUNT=4 DOTNET_TieredCompilation=0 ./Experiments/MetalHost/device auto --graph Monitor.Inspect "$src" "$@" > /dev/null
```

### How placement works

[Graph extraction](../Library/ByteGraph.cs) starts at the requested outputs and follows expanded expression identities. Names, image dimensions and filter coefficients play no role in scheduling. A chain of up to eight proved passes can stay together between forks and joins. A shared intermediate gets one slot. The computational model and its serialized form carry no device choices.

[The scheduler](GraphScheduler.cs) keeps one CPU lane and one Metal lane. Each completion releases just its outgoing edges. A ready operation competes for an available lane based on measured duration, current reservations, the relative benefit of using the GPU and the longest remaining path to a result. A running operation finishes on its assigned device. Buffers are immutable across consumers. A Metal successor can [reuse its producer’s buffer](#keep-intermediate-results-on-metal) directly. Host copies and staging count toward scheduling time.

[Automatic placement](GraphCommand.cs) considers up to two repeated input-size combinations per process. Each needs at least 40 groups. After 24 CPU warmups and five timed CPU requests, it checks whether at least 100 ms of CPU work appears to remain. Those earlier timings estimate the amount of work left. The placement decision itself uses the same input for all three plans.

1. Run the optimized CPU implementation, grouped Metal dispatch and adaptive scheduling in forward and reverse order. If both alternatives take less than a quarter of the fastest CPU time in both rounds, stop repeating the expensive CPU work. Otherwise run the other four permutations so each plan runs twice in each position. Timing includes CPU fusion, scheduling, joins, transfers and getting the requested results back. Compare every intermediate with the CPU reference outside each execution timer.
2. A candidate must take more than 5% less time than CPU in a majority of rounds and across the medians. Estimate savings conservatively using the smaller of the median paired saving and the difference between medians.
3. For a graph with multiple operations, if both alternatives qualify and neither beats the other by the same majority and median tests, compare them directly in four more pairs, reversing the order each time. This tests sustained performance without interleaving a potentially long CPU pass.
4. Charge all calibration time, including device setup, verification and extra trials. Keep CPU unless expected savings over the remaining groups exceed that cost. Choose the eligible plan with the lowest median across all its timed comparisons.

The selected policy persists for that shape during this invocation. Adaptive mode chooses ready work anew on every request. A changed file length bypasses the corresponding estimate. No graph measurements are persisted.

`device auto --graph` writes the trials, candidate savings, minimum additional calls to repay calibration and final choice to stderr when it completes a comparison. `device bench --graph` includes the same report under `placement`. Its `remaining` value is null because it measures steady use without a known request count. This experiment only changes placement for the graph command. The earlier measurements below used the policy in effect at the time.

If Metal is missing, automatic execution uses CPU. On a device outage, Give drains the failed submission, retains completed outputs and schedules the missing pure operations on CPU. A byte disagreement during comparison or an invalid device status stops publication. An oversized concatenation returns status 5 (`InvalidValue`) and empty fields. The next group can still run.

### Current limits and checks

The experimental backend handles arbitrary acyclic connections among proved length-preserving neighborhood loops and `ConcatBytes` joins. Inputs are 1 to 32 byte buffers. Outputs are bytes or a flat record of up to 32 byte fields. Every buffer is bounded to 1 MiB. Analysis allows 256 expanded stream nodes and 64 scheduled operations, subject to the existing expression and proof budgets. Ordered effects, data-dependent graph edges, unknown recurrences and arithmetic outside the existing range proof are outside this route. There is no general GPU execution of effectful Give code.

After building Release MetalHost and RequestHost, run `python3 -IB Experiments/MetalHost/graphs.py` or use `--cpu-only` without Metal. The controls include checked and prepared retained execution, independent arithmetic, generated four-input graphs, reordered fields, duplicate edges, unsafe accesses, a missing bridge, a simulated device loss and a corrupt device reply. Run `python3 -IB Experiments/MetalHost/graphs.py --bench` to collect three process runs and an automatic stream. The test checks encoder order within each command and completion before consumption across commands. GPU execution intervals come from completed Metal command buffers. An intersection with a CPU call measures overlapping time windows and cannot establish continuous utilization.

### Graph measurements on Apple M4 Pro

These earlier measurements used an eager host copy after every Metal operation. See [the paired tests](#keep-intermediate-results-on-metal) for the effect of reusing device buffers.

For the inputs above, the medians across three process medians were 1,166.5 µs on CPU, 1,692.7 µs with all eligible loops sent to Metal in sequence, and 532 µs using the ready queue. Each process ran 21 rounds per policy after warmup with four logical processors available and tiering disabled. This covers the computation, including staging and synchronization. It excludes building the model, compiling kernels, learning the policy and handling files and CSV.

Of 63 scheduled executions, 62 had intersecting CPU and GPU intervals. Both wide averages ran on Metal and the other operations ran on CPU in 60. The first concatenation started before the first wide average returned in 59. Every join started after its own two producers finished.

An automatic stream alternated 512 small and 512 large groups and changed the final large signal inputs. All outputs matched independent calculations. Small groups stayed on CPU. The last 482 large groups used adaptive scheduling and 101 had intersecting CPU and GPU intervals. The device split creates opportunities for overlap. Scheduling delays and device startup can consume the available window.

Two fresh whole-process comparisons used 512 large groups, including loading and encoding, with output sent to the null device. Automatic placement estimated that splitting would save less than the roughly 90 ms calibration cost for the remaining requests and kept the CPU. Those runs took 2.31 s and 2.37 s. The same command with the bridge absent took 2.25 s and 2.49 s. These runs show no clear whole-program gain. The warm computation results are specific to these generated kernels and these single-lane baselines.

### Keep intermediate results on Metal

The graph runner chooses where each intermediate lives. For example, [Monitor.Bands](../ArrayFusionChecks/Monitor.gv) shares a moving average between two calculations.

```give
public SignalBands Bands(bytes samples) {
    var baseline = WideSmooth(samples);
    return SignalBands(WideSmooth(baseline), Changes(baseline));
}
```

When all three transforms run on Metal, the two consumers bind the original output buffer. This removes a 1 MiB copy into a managed array and two 1 MiB copies back into Metal buffers for a 1 MiB signal. If one consumer runs on CPU, it gets a managed copy on first use. The Metal reader can still use the original. Every CPU reader and any repeated output fields share that one managed copy. A result used only for publication or CPU joins can be copied immediately while the CPU works.

The graph runner checks device, input length and a per-invocation ticket at each direct edge. Each scheduled producer owns a separate buffer. Only a successful command with a clean status makes that buffer readable. A CPU fallback can read a completed parent after its GPU child fails. The runner waits for both execution lanes before disposing the sessions. The next invocation cannot consume the previous result.

On Apple silicon this saves memory copies between shared Metal buffers and managed arrays. The buffers use unified memory. Joins run on CPU. Sessions reserve their own input buffers even when dispatch skips the input copy. Only `--graph` uses this cross-operation policy. The source and stored Give model carry no device or residency hints.

From the checkout root on an Apple silicon Mac, run these commands after building the Release MetalHost and RequestHost projects.

```sh
work=$(mktemp -d)
python3 -c 'import random,sys; open(sys.argv[1],"wb").write(random.Random(990).randbytes(1048576))' "$work/samples"
src=Experiments/ArrayFusionChecks/Monitor.gv
./Experiments/MetalHost/device explain --graph Monitor.Bands "$src"
./Experiments/MetalHost/device compare --graph Monitor.Bands "$src" "$work/samples" > "$work/result.csv"
DOTNET_PROCESSOR_COUNT=4 DOTNET_TieredCompilation=0 ./Experiments/MetalHost/device bench --graph Monitor.Bands "$src" "$work/samples" > "$work/times.json"
python3 -IB Experiments/MetalHost/residency.py
python3 -IB Experiments/MetalHost/residency.py --bench > "$work/residency.json"
```

Read `traffic` on a comparison or benchmark sample. `Uploaded` and `Downloaded` count bytes copied into Metal input buffers and out to managed arrays. `DirectEdges` counts producer buffers bound directly by downstream kernels, and `Reused` sums their sizes per edge. `Readbacks` counts actual result copies. The benchmark and comparison also validate hidden intermediates against CPU results in place after the timed interval. This extra verification reads shared storage and is excluded from transfer counts. Ordinary execution never needs those validation reads after calibration.

The graph benchmark runs the same native dispatch with and without direct edges. For the transfer test, both paths dispatch one operation per command. Each timed block pairs a `staged` control with a resident run, then reverses them in `second`. The summary takes the mean of each method’s two times per block and reports the median percentage reduction across blocks. Negative values indicate slower execution. Four logical processors were available and tiered compilation was off. Across five fresh processes of 21 blocks per case on the M4 Pro, all four executions in each block had matching device assignments.

| Program | Policy | Less copying per request | Median paired time reduction | Faster blocks |
|---|---|---:|---:|---:|
| Inspect, image and signals | Adaptive | 512 KiB | 2.2% | 59/105 |
| Inspect, image and signals | Metal transforms | 3 MiB | 5.8% | 80/105 |
| Bands, shared signal | Adaptive | 1 MiB | 5.0% | 68/105 |
| Bands, shared signal | Metal transforms | 3 MiB | 9.8% | 68/105 |
| Trend, independent outputs | Adaptive | 0 | 1.8% | 55/105 |
| Trend, independent outputs | Metal transforms | 0 | 3.1% | 57/105 |

Trend has no eligible graph edge. Its variation makes the small adaptive Inspect difference inconclusive. Both shared examples had lower median time in all five Metal-only transform runs. The adaptive results varied more. These measurements include scheduling, dispatch, synchronization and host output arrays. They exclude compilation, learning the policy, file I/O and CSV encoding.

In a separate whole-process check, each invocation processed 512 groups with automatic placement. Both versions included setup, reading files and CSV encoding to the null device. Inspect took 2.55 s and 2.03 s with the previous binary, then 1.88 s and 1.93 s with reuse (runs ordered old, new, new, old). Bands took 1.99 s and 1.95 s previously and 1.78 s and 1.60 s with reuse. The scheduler sometimes picked different policies across launches. These are two observations per version, with no isolated estimate of the whole-process benefit from copies alone.

### Group GPU operations

A graph slot can contain several passes. Now several slots can also share one Metal command buffer. Give preserves the separate calculations and their outputs. The CPU waits once per command. The source, computational model and CPU code are unchanged.

* When all eligible transforms use Metal, the scheduler counts the CPU joins on the longest path to each slot. It finishes joins at each level, then groups up to eight transforms at that level in dependency order. Independent inputs can have different lengths. In `Monitor.Inspect`, seven transforms fit in the first command. The strip needs a CPU concatenation before its final transform can run in the second command.
* With both lanes available, Give measures individual operations during calibration. For each ready transform it considers adding descendants whose sole input would be produced in that command. It adds a child when its measured GPU execution time is positive and below its CPU cost. The estimate includes one full submission cost for the first transform and GPU time for each added child. Other ready branches stay available to the CPU. The full graph timings in `auto` include the costs of waiting for the whole group, transfers and CPU work.
* Each transform writes a different tracked buffer. Separate encoders keep producers ahead of their consumers. Only a completed command with clean status for every member can release its results. An unavailable GPU in `auto` sends the unfinished work to CPU. A corrupt status or a mismatch stops publication.

Read `Submission` and `Position` in a graph trace. Zero submission means CPU. Positive IDs identify Metal commands in submission order. Positions start at zero. Members share the command's interval. Give counts that interval once when reporting overlap. There are no individual kernel timestamps inside a group.

Run from the checkout root on an Apple silicon Mac after building the Release MetalHost. The last two commands compare CPU execution with .NET hardware intrinsics enabled and disabled, first with four logical processors available and then with one.

```sh
work=$(mktemp -d)
python3 -IB Experiments/MetalHost/commands.py
python3 -IB Experiments/MetalHost/commands.py --bench > "$work/commands.json"
python3 -IB Experiments/MetalHost/commands.py --cpu-control > "$work/cpu.json"
python3 -IB Experiments/MetalHost/commands.py --cpu-control 1 > "$work/cpu1.json"
```

The `commands.trials` array in each non-CPU graph benchmark sample compares separate submissions with grouped submissions. Both reuse intermediate buffers. The first and last trials use one strategy, the middle two use the other, and `groupedFirst` alternates by round. The top-level timing remains the earlier single-submission-per-slot baseline for the transfer experiment.

These are warm M4 Pro results for the same Give code, four logical processors, tiering off. Each row uses five fresh processes and 21 paired blocks per process. Times are medians of the two-run means. Percentages are medians of the paired reductions. These include scheduling, waiting and result copies. Compilation, calibration, independent intermediate checks, file handling and output encoding are outside the timer.

| Program and input sizes in KiB | Metal commands | Separate µs | Grouped µs | Time saved | Faster blocks |
|---|---:|---:|---:|---:|---:|
| Inspect, 512 + 512 + 128 | 8 → 2 | 1415 | 689 | 52.5% | 105/105 |
| Bands, 1024 | 3 → 1 | 719 | 473 | 35.2% | 103/105 |
| Trend, 1024 + 512 | 2 → 1 | 688 | 531 | 20.9% | 102/105 |
| main, 512 + 512 | 2 → 1 | 378 | 250 | 34.6% | 104/105 |

The table assigns every eligible transform to Metal. Adaptive placement also changes which work runs on each processor. Inspect took 10.0% less time across all adaptive blocks and 3.6% less in the 63 blocks with identical assignments. Bands took 48.2% less across all adaptive blocks. Its 21 matched blocks showed no clear difference. Trend and main had little change under adaptive placement. For main the CPU baseline was already faster at 177 µs.

A separate whole-process check used 512 requests per invocation with automatic placement. It included input files, calibration and CSV encoding to the null device. Inspect took 2.47 and 1.94 seconds before grouping, then 2.37 and 1.94 seconds with grouping. Bands took 1.76 and 2.06 seconds before, then 1.90 and 2.10 seconds with grouping. Both versions kept main on CPU at 1.10 to 1.13 seconds. Each comparison ran in old, new, new, old order. The selected policies varied. These runs show no reliable end-to-end improvement.

### CPU comparison

The [CPU emitter](../Library/Cil.Stencil.cs) uses hardware-accelerated 128-bit vectors for eligible neighborhoods and scalar code for the tail. The CPU control ran the same generated main calculation on two 512 KiB buffers. The outputs matched in every process. With one logical processor available, the median of four process medians was 435 µs with hardware intrinsics enabled and 5,862 µs disabled, about 13.5 times as long. Each process contributed 21 warm CPU runs. The switch changes hardware acceleration throughout .NET, so this comparison cannot isolate a single instruction.

With four logical processors available the enabled medians were 173 to 193 µs. The disabled medians varied from 1,742 to 5,974 µs. The scheduler can change how many workers it uses. The one-worker comparison removes that source of variation.
