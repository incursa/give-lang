# PARSEC Dedup on .NET

Run from the repository root with .NET 10 and system libz with `uncompress2` on a little-endian LP64 host. Tested on arm64 macOS. The measure script uses Python 3.10+ and its standard library. Build outputs stay under `tmp/dedup`. The root application should exclude `Benchmarks/**/*.cs` from its own compile glob.

```sh
sh Benchmarks/Dedup/run.sh check
python3 Benchmarks/Dedup/measure.py --out tmp/dedup-generated.json
```

The first command builds the generated DLL and runs the guard, failure, backpressure, malformed archive and deterministic round-trip tests. The second runs the offline matrix on four **generated** controls, checks pinned decision hashes, tests the maximum chunk length and checks failed output publication. Use a fresh output name for every run.

Use the [matched encoder regions](../DedupReference/README.md#matched-encoder-regions)
for performance comparisons with native PARSEC. The `roi` subcommand
preloads the input, emits wall and CPU durations, and leaves validation to
the comparison driver. The older `measure.py` runs include different work.

For archive parity and the PARSEC core inputs, prepare the sibling reference once. This step fetches public source and data. Only point `--reference` at a trusted local build.

```sh
python3 Benchmarks/DedupReference/run.py prepare
python3 Benchmarks/Dedup/measure.py --reference tmp/dedup-reference --repeat 5 --out tmp/dedup-native.json
```

The runner checks the revision and binary hashes against the preparation manifest. It compares the native decision kernel, requires **byte-identical archives** for each cutting policy on the same system zlib, decodes native archives, and gives each managed encoder's output to the native decoder. Without a reference, it compares managed archives to each other and decisions to native golden hashes. The two commands exercise the same C# and CIL implementations.

## Index preloaded input

The `roi` command also accepts `--schedule indexed` and `--schedule partitioned`.
With pthreads cuts, both find the exact coarse boundaries and then build lists
of fine chunk ends. Each coarse boundary resets both rolling histories.
`indexed` builds the lists on the caller. `partitioned` uses
`CollectionExecution.Map` to build them independently. Both yield the same
ordered chunks to the windowed driver with the same worker budget. Serial
cuts use the normal scanner since they have no independent coarse regions.

The C# provider supplies the two Rabin prefix functions to the same
[range runtime](../../Experiments/Runtime/RangeExecution.cs) used by
[LogScan](../LogScan/). The generated rule controls classification and
conditional compression. The runtime finds the legal region boundaries,
schedules independent refinement and returns offsets in original order.
It accepts at most eight regions per batch here. The 16 MiB index budget
covers actual rented bucket capacities, including completed regions waiting
for their consumer. Each interior record needs at least 32 bytes. The last
record may be shorter. When one index exceeds the budget, the runtime
enumerates that region serially from its true reset.

Preloaded data must be stable during enumeration. The budget excludes
the input, chunk copies, object headers, pool retention and downstream
window storage. The window counters for workers, reservations and queues
exclude the index map. Both indexing and refinement are inside the
encoder timer. Neither indexed policy is offered for nonseekable streams.

Run `dotnet run -c Release --project Experiments/StreamInputChecks` to
exercise short reads, the long-range fallback, cancellation and chunk parity.
See [managed stage probes](../DedupProfile/) and [native stage probes](../DedupNativeProfile/)
for separate instrumented runs.

## Single runs

```sh
sh Benchmarks/Dedup/run.sh build
app=tmp/dedup/bin/Dedup.dll
src=tmp/dedup-reference/inputs/mixed.dat
dotnet "$app" kernel --input "$src" --mode cs --warmup 2 --repeat 5
dotnet "$app" encode --input "$src" --output tmp/example.ddp --mode cil \
  --cuts pthreads --workers 2 --window 64 --trace tmp/example.trace
dotnet "$app" decode --input tmp/example.ddp --output tmp/example.raw
cmp "$src" tmp/example.raw
```

Both `kernel` and `encode` accept `--mode cs|cil`, `--cuts serial|pthreads`, `--workers 1..256` and `--window 1..4096`. Defaults are CIL, serial cuts and 64 slots. Encode uses the visible processor count capped at 256. Kernel defaults to one worker. The cutting policy is independent of worker count. All commands report JSON on stdout and exit nonzero on errors. Existing output files are refused. Use stable benchmark files and distinct paths.

### Choose an encode schedule

| `--schedule` | Input and execution |
| --- | --- |
| `window` (default) | Fresh arrays and a barrier between bounded batches |
| `rolling` | Fresh arrays, ordered refill as each head commits |
| `owned` | Rolling with pooled chunk copies and capacity accounting |
| `adaptive` | Owned with observed per-stage costs and caller assistance |
| `cooperative` | Owned with the coordinator taking a queued kernel before it would sleep |

The kernel command always measures the windowed decision prefix. For rolling reports see the [counter definitions](../../Experiments/Library/Streams.md#rolling-execution). The ordered schedule is an invocation policy. Changing it leaves the item graph and cutting algorithm intact.

## Work and ownership

1. [Rabin.cs](Rabin.cs) streams bytes using polynomial `0x45c2b6a1`, a 32-byte window and mask `0xfff`. PARSEC calls `rabininit(0)`, so the outgoing table is the identity. The declared 1 KiB minimum is unused. Serial cuts use only fine scans. The pthreads policy runs an additional scan starting 2 MiB after each coarse cut. Each coarse boundary terminates the current fine chunk. The host computes both scans in one traversal.
2. [Rules.msf](Rules.msf) expresses one item. It requests a digest, uses ordered Remember on the seen index, selects tag 1 for a new chunk, deflates only on that arm, and calls ordered Append on the output. The opt-in [stream compiler](../../Experiments/Library/Streams.md) proves the whole graph, emits the branch polarity and selects the runtime driver. The original scalar method remains available with its ordinary snapshot ABI.
3. [Pipeline.cs](Pipeline.cs) binds a stable input iterator, [SHA-1 and system zlib](Buffers.cs), a private full-key set, and a sink. CIL mode calls `Rules.EncodeStream` or `Rules.EncodeOwned` once. The measurement prefix calls `Rules.EncodeDecisions` and never admits a compressor or sink. The C# control calls the **same** runtime directly with the equivalent tag rule. Neither application mode manages tasks. A change affecting both modes cannot be attributed solely to generated CIL.
4. By default [OrderedStream](../../Experiments/Runtime/OrderedStream.cs) admits one bounded window, projects in parallel, classifies in input order, runs selected transforms in parallel and commits in input order. Only the first occurrence may become a literal. The maps draw helpers from the shared CPU budget as work warrants. Each admitted item keeps its raw array until commit or cleanup. The working buffers are borrowed for one synchronous provider call at a time. Rolling runs replace the batch barrier with per-item refill. A failed invocation discards its private table and staged output.
5. [Codec.cs](Codec.cs) writes little-endian magic 123456 and codec byte 0, then a byte tag, unsigned 64-bit little-endian payload length and payload. Tag 1 carries the exact system `compress()` default zlib stream. PARSEC calls this option gzip. Tag 0 carries the prior chunk's SHA-1. The optional trace concatenates 29-byte records in order, each comprising LE64 raw length, wire tag and 20 raw digest bytes. Its SHA-256 is `decisions_sha256`.
6. The shared host decoder checks framing, prior references and exact zlib consumption. It replays earlier literals by seeking in its reconstruction file. Encode requires identical decoded decision statistics and byte-for-byte reconstruction before publishing. Each file moves from a fresh sibling temporary file. Optional trace and archive publication are separate moves. Cancellation is cooperative between reads, callbacks and records. An already-running native call or synchronous write may finish. A hard process kill may leave temporary files.

## Bounds and interpretation

B stops reading at the window or after crossing 8 MiB of raw chunks. The raw batch stays below 8 MiB plus one maximum chunk. The runtime also limits charged bytes to 128 MiB. Before pulling it leaves room for an unknown maximum chunk. After pulling it charges the raw length (pooled capacity in owned, adaptive and cooperative modes) plus bucket capacities for both the digest and the maximum compressed payload, even for eventual skips. The deflate bound is `13 + ceil(16389 × length / 16384)`. The installed zlib bound is checked before writing. Additional storage outside this accounting includes a 64 KiB read buffer, chunk scratch, idle pooled arrays, metadata and zlib workspaces. The table grows with distinct digests. Both directions reject more than one million keys and chunks larger than the upstream decoder's 10,000,000-byte bound. Disk space must accommodate the archive and a full verification copy. This benchmark targets trusted data. SHA-1 is required for compatibility, and the format has no whole-file checksum or end marker. Standalone decode cannot detect omission of complete trailing records. Only zlib mode is implemented.

| Track | Timed work | Outside the interval |
| --- | --- | --- |
| A | Warm in-process serial cuts, SHA-1, ordered claim and decision recording, including runtime batching and managed chunk copies | Input read, result array allocation, SHA-256 of decisions, compression and I/O |
| B encode | First invocation in a fresh process, file open through close, including decision hashing and optional trace writes | Process startup, verification, final file hashes and publication |
| B process | Entire checked CLI subprocess including launch, verification and JSON | Driver comparisons and independent native runs |

A preloads the input and retains decisions to digest afterwards. The reference C kernel uses input pointers, a different table and SHA implementation. The closest match for isolating interop is C# versus CIL. The reference B process has different verification and startup costs. Avoid treating those wall times as an isolated language comparison.

The matrix uses two warmups for A and alternating C#/CIL process order per B repeat. Each B sample records Stopwatch ticks and frequency, stage wall times, process CPU, managed allocations, GC counts and working set after encode. Working set is a snapshot. The four stage timers exclude scanning, opens, closes and other setup. Cold timings include first-use costs. Peak raw bytes count admitted chunk contents. Skips count uncalled compressors. Each sample records queued helpers and peak occupied map lanes. A queue action alone cannot establish overlap. See [gated runtime tests](../StreamChecks/) and [historical comparison](../StreamParity/). OS scheduling, CPU frequency, filesystem caching and other machine load are uncontrolled. Treat samples as exploratory.

## Controls and provenance

The generated stream is SHAKE256 of ASCII `dedup-r19`. Unique uses the first 8 MiB, mixed repeats the first 1 MiB eight times, aligned repeats the first 1,052,048 bytes eight times, and zeros contains 65,536 NULs. For mixed, serial cuts yield 2,048 literals and zero references. Pthreads cuts yield 510 literals and 1,501 references. Comparing those policies as a worker-count sweep would change the work. The optional test and simdev inputs come from the [pinned PARSEC core mirror](https://github.com/bamos/parsec-benchmark/tree/5adc83efd9e35ce1191934a7b84599b18d26aa31/pkgs/kernels/dedup/inputs) under its [suite license](https://github.com/bamos/parsec-benchmark/blob/5adc83efd9e35ce1191934a7b84599b18d26aa31/LICENSE).

This independent implementation follows [PARSEC 3.0 Dedup](https://github.com/cirosantilli/parsec-benchmark/tree/9484e00b731815533b0014c5db8615865cafa8c0/pkgs/kernels/dedup/src), especially rabin.c, encoder.c, dedupdef.h, util.c and decoder.c. Credit Minlan Yu and Christian Bienia, Princeton University. The [suite license](https://github.com/cirosantilli/parsec-benchmark/blob/9484e00b731815533b0014c5db8615865cafa8c0/LICENSE) is BSD-3-Clause. The native reference uses its bundled [OpenSSL/SSLeay SHA code](https://github.com/cirosantilli/parsec-benchmark/blob/9484e00b731815533b0014c5db8615865cafa8c0/pkgs/kernels/dedup/src/openssl/LICENSE). The managed variants use .NET SHA-1 and dynamically link [system zlib](https://zlib.net/zlib_license.html). No upstream source, binaries or datasets are included here.
