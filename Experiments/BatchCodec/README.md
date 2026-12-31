# A Give batch codec

[Single.gv](Single.gv) takes one input and uses one ordinary loop to encode and read back 250,000 variable-length records. A separate ordered fold computes the checksum used by [Blood's wire benchmark](https://github.com/anomalyco/blood/blob/v0.0.19/bench/bvr/suite_ext.blood#L997). Give owns the record operations, cursor, bounds checks and checksum. The compiler emits an executable CIL assembly, including the file and timing interface. Native AOT takes that same assembly as input. There is no F# or C# batch driver.

## Try it

From the repository root, use the .NET 10 SDK with Native AOT prerequisites, Python 3.11+ and Bash. The Apple Silicon run used Apple command line tools and Homebrew OpenSSL 3 and Brotli libraries. Use a patched SDK and check the Native AOT package audit before deployment.

```sh
work=$(mktemp -d)
bash Experiments/BatchCodec/run.sh --single "$work/run"
cat "$work/run/jit/api.json"
dotnet "$work/run/jit/GiveBatch.dll" 0 --checksum "$work/run"/input/*
DOTNET_TieredCompilation=0 dotnet "$work/run/jit/GiveBatch.dll" 0 - "$work/run"/input/*
mkdir "$work/wire"
"$work/run/aot/GiveBatch" 1 "$work/wire" "$work/run"/input/*
```

Expect checksum `4667030636082247010`. The single-input deployment accepts `--checksum` for one invocation without file output. The first argument sets a worker ceiling. Use 0 for automatic selection, 1 for the serial control or 2 through 4 for a lower or equal ceiling. An existing empty output directory receives one file per input, numbered from 0. Concatenate in numeric order. Existing files cannot be overwritten. With `-` the executable warms up once and reports five samples with the checksum, elapsed ticks, clock frequency, allocation counter and each page's worker, time interval and byte count. Input generation, file I/O and printing are outside the measurement.

[run.sh](run.sh) packages `Single.main` with `--single` or the older [16-input example](Batch.gv) by default. Both link with [Give.Binary](../TypesBcl/Binary/VarInt.gv). The script emits CIL and runs [byte verification](verify.py) in both modes. To emit the same executable again with the checkout launcher, use `./give build-batch "$work/run/Batch.json" "$work/another"`. [BatchHost.csproj.in](BatchHost.csproj.in) supplies the SDK publishing settings and copies the emitted assembly into the native compiler's input. The script compares the two files.

For differential tests against ordinary checked and prepared Give, run these after the build.

```sh
dotnet build Experiments/RequestHost -c Release -m:1 -nr:false
python3 -IB Experiments/BatchCodec/check.py
```

## What Give infers

The single-input example contains no page count, split markers or worker requests.

```give
for (var i = 0; i < ByteCount(rows) / 41; i++) {
    var recordBytes = Encode(rows, i * 41);
    size = size + ByteCount(recordBytes);
    values = Append(values, Read(recordBytes));
}
```

[BatchPlan.cs](../Library/BatchPlan.cs) proves that every read by the encoder stays in one fixed-width input row. The decoder receives only that row's actual encoded bytes. The only carried values are the sum of the lengths and an append-only column. The deployment bound proves the length sum fits an int. Parallel execution reduces the resulting column in order after the map finishes. The checksum depends on the total byte count before it can process the first value.

[Cil.Batch.cs](../Library/Cil.Batch.cs) chooses contiguous ranges from input length at runtime. It targets 512 KiB of input per range, subject to the per-range byte and visit limits. At 128 KiB it provides at least four ranges where possible. There are at most 32 ranges and four workers, further limited by processor count. The same boundaries apply with a one-worker ceiling. Each range uses private storage and the join observes the earliest failing row in source order. When file output is requested, ranges are written in order to file `0` after a successful run.

The 41-byte input layout produces 20 ranges for 250,000 records. The largest possible encoded row is 48 bytes. This experimental `build-batch` profile bounds input, wire capacity and decoded column separately to 16 MiB, giving a limit of 349,525 records for this layout. The wide input is a deployment feature. Ordinary checked Give retains its existing value and iteration limits. The checked and prepared differential tests use small inputs. Full-size verification uses independent bytes and checksums.

[Messages.gv](Messages.gv) changes the input stride, endianness, payload bound and checksum. The tests also reverse accumulator declarations and update order, change the seed and finalizer, and force competing errors. A dependent offset, carried checksum in the map, cross-row access, early exit or explicit sequencing invalidates this proof. Unsupported graphs fail with `GV3010`. This analysis cannot discover record boundaries in an arbitrary pre-encoded stream. The original explicit-page path still supports independent inputs and a different fold order in [Packets.gv](Packets.gv).

## Storage lifetime

The source and package stay unchanged. In the one-input map, only the length and decoder need each record. Once both have their scalar results, the next iteration can reuse the same storage. Give computes the maximum per-record capacity from the encoder fragments. Here that gives a 48-byte scratch buffer per range. It writes and reads real bytes on every iteration. A file request also copies each initialized prefix into a private capture buffer before reuse. Those extra output allocations are outside the checksum-only measurements.

On one worker, Give can move the fold into the loop if it proves the arithmetic cannot fail for any pair of unsigned inputs. Otherwise an early overflow could mask a later invalid record. A literal seed is available immediately. If the seed depends on total encoded length, Give first computes widths using bounded reads, including the significant bits of each integer. Invalid sizes are clamped for this estimate only. The actual loop still validates every requested size and reports the original error. This eliminates the decoded column. The [tests](check.py) include both seed forms and a potentially overflowing fold that must stay buffered.

On multiple workers each range still stores one eight-byte value per row. This lets the workers finish independently and avoids a serial scan before the parallel work. An experiment reusing four ranges at a time reduced allocations to 415 KB but increased elapsed time from 2.97 to 3.61 ms in a separate 14-round JIT comparison. The compiler keeps the faster path.

## Check the default JIT

The [CIL emitter](../Library/Cil.md#loop-optimization-at-first-use) requests
full optimization for the per-record methods and loops. From the directory
created by `run.sh --single`, compare the normal invocation with a diagnostic
run. The latter prints machine code to a separate file and can perturb timings.

```sh
dotnet jit/GiveBatch.dll 0 - input/*
DOTNET_JitDisasm='Give.Generated.Batch:*' DOTNET_JitStdOutFile="$PWD/batch.asm" \
  dotnet jit/GiveBatch.dll 0 - input/*
grep 'Assembly listing' batch.asm
```

On the M4 Pro with .NET 10.0.10, `Encode`, `Decode`, `Combine` and
`Reduce` showed `FullOpts` on the automatic path. The launcher and scheduler
kept normal tiering. The historical comparison script below disables
tiering for controlled runs. Use a fresh shell with default .NET settings
for the short-run comparison above.

## Compare with Blood

Pass an already built Blood BVR executable after the destination in [run.sh](run.sh), using another new output directory. Set `BVR_SUMS` if `bench/bvr/sums.tsv` is outside the executable's directory. [measure.py](measure.py) rotates the five configurations across 20 rounds. Its optional `--baseline PATH` adds four previous Give builds and rotates all nine configurations across 36 rounds. Each process contributes its median of five. The comparisons below used two such runs on an M4 Pro, with identical Give package and input bytes and tiering disabled.

| 250,000 records | Prior median | Current median | Current allocation counter |
|---|---:|---:|---:|
| JIT, one worker | 9.162 ms | 8.670 ms | 2,888 B |
| Native AOT, one worker | 9.172 ms | 8.622 ms | 2,888 B |
| JIT, automatic | 3.093 ms | 2.965 ms | 2,005,720 B |
| Native AOT, automatic | 3.066 ms | 2.956 ms | 2,005,792 B |
| Blood 0.0.19, single-threaded | | 7.702 ms | 5,000,008 B |

The old Give paths allocated about 14 MB per invocation. Every automatic sample used four overlapping workers. Both automatic modes finished ahead of stock Blood in 72 of 72 rounds. Blood led each single-worker mode in 69 rounds. No parallel Blood implementation was measured.

Give checks each freshly written record and reuses its storage. Blood builds a whole wire buffer before reading it. Their allocation counters, input layouts and warmup differ. The table compares steady checksum workloads, excluding startup, fixture generation and file I/O. The separate output test compares all 4,175,116 Give bytes with [the independent encoder](fixture.py). Blood reports the checksum.

[scaling.py](scaling.py) runs a separate worker sweep on macOS or Linux. From the output directory run it with Python 3. It records per-batch times and whole-process CPU and wall times including startup, warmup and file reads.
