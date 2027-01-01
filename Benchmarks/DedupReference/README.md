# PARSEC Dedup reference

From the repository root, on a little-endian 64-bit POSIX host with Python 3.10+, recent Git, curl, GNU Make, a C compiler, pthreads, zlib development files and OpenSSL headers, run

```sh
python3 Benchmarks/DedupReference/run.py all
python3 Benchmarks/DedupReference/test_reference.py -v
```

All network inputs, build products, the manifest and `evidence.json` go under `tmp/dedup-reference/`. Use one runner at a time per checkout. The first command fetches pinned public inputs and code, builds with at most two make jobs, then verifies every sample. It prints the report as JSON. Set `CC` to a compiler executable and `OPENSSL_PREFIX` to a prefix containing `include/openssl` if needed. Darwin also checks the default Homebrew OpenSSL 3 prefixes. No installation or PARSEC environment setup is performed.

- `prepare` only fetches and builds. Use `--generated-only` with `prepare` or `all` to omit the public data downloads.
- `bench --cases mixed aligned --threads 1 2 --warmup 1 --repeat 5` reuses the build, checks hashes and replaces the report. An empty `--threads` list omits pthread measurements.
- `verify INPUT DDP [--expect-decisions HEX]` checks a supplied stream in Python. Include the expected digest to require matching cuts and deduplication decisions. The raw and zlib codecs are supported. Use short relative filenames with the native executables, which have 256-byte path buffers.

## Matched encoder regions

Use the [native hook adapter](roi_hooks/) and the [managed ROI command](../Dedup/Roi.cs).
From the root, with the reference prerequisites above and .NET 10, run

```sh
python3 -B Benchmarks/DedupReference/run.py prepare
python3 -B Benchmarks/DedupReference/roi.py
sh Benchmarks/Dedup/run.sh check
python3 -B Benchmarks/DedupAot/build.py --library-dir tmp/dedup/bin
python3 -B Benchmarks/DedupAot/check.py
python3 -B Benchmarks/DedupReference/compare_roi.py --aot --cases simdev unique mixed aligned zeros --repeat 5 > tmp/roi.json
python3 -B Benchmarks/RoiAudit/audit.py tmp/roi.json --artifacts-root . --controls > tmp/audit.json
python3 -B Benchmarks/RoiAudit/view.py tmp/roi.json -o tmp/roi.html
```

Omit the two [Native AOT](../DedupAot/) commands and `--aot` to run without the
native .NET toolchain. For a generated-only smoke test, use `prepare --generated-only`
and `--cases zeros --repeat 1 --variants native cil-window` without `--aot`.

To isolate [parallel chunk discovery](../Dedup/README.md#index-preloaded-input),
use the same builds and run the following block. Compare indexed and partitioned
within each deployment. Both use the same downstream window schedule.

```sh
python3 -B Benchmarks/DedupReference/compare_roi.py --cases simdev unique mixed aligned zeros --cuts pthreads --repeat 9 --variants native cil-window cil-indexed cil-partitioned aot-window aot-indexed aot-partitioned aot-cooperative cs-partitioned > tmp/partition.json
python3 -B Benchmarks/RoiAudit/audit.py tmp/partition.json --controls --artifacts-root . > tmp/partition-audit.json
python3 -B Benchmarks/RoiAudit/view.py tmp/partition.json -o tmp/partition.html
```

The reference uses its original ROI calls. Both timers cover processing
preloaded data, opening and writing the archive, worker startup, drain and
close. Initial table creation and preload occur before both clocks. Managed
staging publication and JSON occur after. No fsync, event capture, decision
logging or independent verification enters either region. Native pipeline
queues are set up before timing. Managed scheduler setup, counters and any
first-use JIT within the driver count. The C# control shares the managed
runtime. The generated driver calls host chunking, SHA-1, index, zlib and
file providers. Compare deployed configurations, recording runtime versions.

Each process gets a fresh output. One discarded block precedes shuffled
measured blocks. The report keeps raw monotonic wall, aggregate process CPU
and enclosing process wall in nanoseconds. CPU can exceed wall. Compare
like input and **like cuts** only, even if both archives reconstruct the
same file. Serial uses one worker. Pthreads `-t 2` uses eight pipeline
threads across stages. The managed cap of eight includes the caller.
Neither ensures equal utilization. The harness requires exact uninstrumented
archive bytes, pinned decision hashes and reconstruction on every launch.
The [offline audit](../RoiAudit/) independently rebuilds archives and
checks all trial assignments. Run before rebuilding artifacts.

## Original kernel and process timings

**A. In-memory serial kernel.** Our `kernel.c` driver links the upstream serial `rabin.o`, `sha.o` and `hashtable.o`. Each monotonic-clock sample covers table creation, Rabin initialization, segmentation, SHA-1, lookup/insertion, recording decisions and table destruction. It excludes input loading, allocation of the decision array, serialization, Python checks, compression and file output. The driver consumes nonempty inputs up to 128 MiB. It uses contiguous input and records in place of the application's chunk objects and buffer management. `bin/kernel FILE N` emits N binary frames, each with two little-endian uint64 values (elapsed ns and count) followed by that many decisions.

**B. Whole application.** The benchmark executes upstream `bin/serial` or `bin/pthreads` with the PARSEC run configuration `-c -p -v -t N -i INPUT -o OUTPUT`. The Python wall clock spans a fresh encoder process, including startup, preload, file I/O, statistics and exit. Uncached disk access and durable writes are not guaranteed. Both the independent parser and upstream serial `-u` must recover the original bytes after every encode, outside the timer. No MSF runtime, PARSEC hooks, CPU pinning or artificial queue throttling is used. Warmups are checked and stored separately. A and B have different timing scopes.

For each chunk, hash the concatenation of little-endian uint64 raw length, one byte (1 literal or 0 reference) and 20 raw SHA-1 bytes. The SHA-256 of that sequence is `decisions_sha256`. Golden values in `run.py` came from the pinned encoder streams, separately by segmentation policy. A must match serial B. File SHA-256 is also recorded and checked for repeatability within a run. Compressed bytes can depend on zlib version.

## Source and algorithm

[cirosantilli/parsec-benchmark](https://github.com/cirosantilli/parsec-benchmark/tree/9484e00b731815533b0014c5db8615865cafa8c0/pkgs/kernels/dedup) at `9484e00b731815533b0014c5db8615865cafa8c0`, package 3.0, Git tree `c5f80800b314743b79b39c3e65f5b4e59a95959c`. The script builds the package Makefile with GNU C11, -O3 and -I. so bundled SHA headers take precedence. It uses system zlib, external OpenSSL configuration headers and PARSEC's own extracted SHA-1 implementation. It does not link system libcrypto. Serial source is unchanged. On Darwin only, a temporary pthreads build copy drops the single ENABLE_SPIN_LOCKS definition in mbuffer.c to select the existing mutex branch because pthread spin locks are unavailable. All other package code is unchanged.

- SerialIntegratedPipeline uses 128 MiB read buffers and carries the unfinished tail. In rabin.c, a fresh chunk starts from zero with polynomial 0x45c2b6a1. The first check occurs after 32 bytes, then after each byte until the low 12 bits are zero or the input ends. A shorter tail survives. The declared 1024-byte MinSegment does not constrain cuts. The actual initialization argument is 0, making the outgoing-byte table the identity. After the initial window, XOR the outgoing byte before the shift, append and table reduction. Initializing with 32 changes the benchmark.
- Deduplication uses the full chunk SHA-1 as key, with a hash based on its first word. On a miss the default “gzip” option calls zlib compress for one independent zlib stream. A hit skips compression. On the tested ABI the header is LE32 123456 and codec byte 0 (zlib) or 2 (raw). Each record is a byte tag, LE64 payload length and either literal bytes or a SHA-1 back-reference to a prior literal.
- Pthreads first jumps 2 MiB and searches for a coarse cut, then refines each coarse region independently. One Fragment thread feeds N FragmentRefine, N Deduplicate and N Compress threads, then one Reorder thread writes in sequence. Thus -t 2 requests eight pipeline threads plus the coordinating main thread. The OS schedules them. Queue groups serve at most four workers per parallel stage, with 2²⁰ slots per queue. Hits bypass compression. Reorder can wait for a compressed representative and emits a literal at the first output occurrence even if a different occurrence won the concurrent lookup. Skip counts are inferred from references. Queue waits and CPU utilization are uninstrumented.
- [Lee et al., *On-the-Fly Pipeline Parallelism*, Fig. 4 and §10](https://www.cse.wustl.edu/~angelee/home_page/papers/pipep-topc.pdf) describe ordered acquisition and lookup, parallel conditional compression and ordered output for Cilk-P. They discuss throttling, I/O and oversubscription. This build runs the distinct PARSEC five-stage pthread implementation. It does not implement PIPER or reproduce their pinned-core experiments.

## Data and measured checks

The PARSEC 3.0 core **test** and **simdev** inputs come from [the initial unmodified core import](https://github.com/bamos/parsec-benchmark/tree/5adc83efd9e35ce1191934a7b84599b18d26aa31/pkgs/kernels/dedup/inputs). The code mirror omits these archives. Both archive and extracted member SHA-256 values are pinned in `prepare.py` and exported with the source URLs. test.dat is 6 bytes. hamlet.dat is 1,116,160 bytes and is passed intact as simdev.dat. Larger sim and native datasets were not measured.

Generated controls use SHAKE256 on ASCII `dedup-r19`. **unique** is the first 8 MiB. **mixed** repeats the first MiB eight times. **aligned** repeats the first 1,052,048 bytes eight times, ending each copy on the first serial cut beyond 1 MiB. **zeros** contains 65,536 zero bytes.

Exploratory measurements on Darwin arm64, Apple clang 21.0.0 and zlib 1.2.12 under concurrent work. Medians in ms over five measured runs after one warmup, fixed order, no isolation. The two right columns count literal records, hence compression work.

| Input | A | B serial | B pthreads -t 1 | B pthreads -t 2 | Serial literals | Pthread literals |
|---|---:|---:|---:|---:|---:|---:|
| test | 0.035 | 3.494 | 4.802 | 5.135 | 1 | 1 |
| simdev | 3.880 | 31.755 | 27.305 | 17.801 | 282 | 282 |
| unique | 27.554 | 150.495 | 100.065 | 63.309 | 2,013 | 1,993 |
| mixed | 28.833 | 154.368 | 40.943 | 29.209 | 2,048 | 510 |
| aligned | 27.946 | 65.908 | 87.649 | 53.132 | 239 | 1,547 |
| zeros | 0.215 | 14.947 | 15.949 | 16.621 | 1 | 1 |

The direction reverses on the two repeated inputs. Serial and pthreads produced 8,429,741 and 2,167,561 bytes on mixed, then 1,105,368 and 6,444,269 on aligned. Compare scheduler performance only at matching decision digests and work counts. Compression volume and ordered I/O are plausible costs. These timings do not isolate their shares. All 36 A samples matched serial decisions and all 108 B encodes round-tripped, including warmups. The separate test command exercises 1/31/32/33/64/65-byte inputs, alternate valid cuts, bad references, truncation, repeated literals and malformed zlib framing.

## Attribution

The scripts and kernel driver are local benchmark glue. No downloaded code, binaries or data are distributed here. PARSEC is copyright Princeton University under the [suite BSD license](https://github.com/cirosantilli/parsec-benchmark/blob/9484e00b731815533b0014c5db8615865cafa8c0/LICENSE). Dedup credits Minlan Yu and Christian Bienia, with separate BSD notices for Christopher Clark and Princeton University in the hashtable files. The bundled OpenSSL 0.9.8j subset carries the [OpenSSL and original SSLeay licenses](https://github.com/cirosantilli/parsec-benchmark/blob/9484e00b731815533b0014c5db8615865cafa8c0/pkgs/kernels/dedup/src/openssl/LICENSE). Preserve upstream notices if redistributing. The locally built executables include software developed by the OpenSSL Project for use in the OpenSSL Toolkit, cryptographic software by Eric Young and software by Tim Hudson.
