# Bounded ordered chunk processing

This .NET 10 experiment tests a possible streaming contract with generated inputs. All iteration, scheduling, hashing, indexing, compression and output run in a **handwritten C# host**. No MonadSharp source, generated CIL, automatic parallelism or upstream implementation runs here. The [Dedup implementation](../Dedup/) and [reference](../DedupReference/) cover other parts of that comparison.

## Run

From the repository root with .NET 10 and a POSIX shell, run any of these commands. Builds use a local empty package feed and at most two build jobs. The shell wrapper keeps build products under `tmp/streaming` and passes through paths relative to your current directory.

```sh
sh Benchmarks/Streaming/run.sh --test
sh Benchmarks/Streaming/run.sh --workers 2 --samples 7
sh Benchmarks/Streaming/run.sh build
dotnet tmp/streaming/app/Streaming.dll --serial --samples 7
python3 Benchmarks/Streaming/measure.py > tmp/streaming/synthetic.json
```

The .NET project can also be built directly on Windows. Only the optional comparison script needs Python 3. Single runs print one JSON object. The built-in generator (`--count 1024`) produces 512–16,384 byte chunks mixing low and high entropy. Every fourth chunk repeats its group's first. Expect 8,283,077 raw bytes, 1,024 hashes, 768 compressions and 256 skips. The ordered decision SHA-256 is `d8250649904e8d7eb4eff90ec3429f6a441b8d8f43c1aa4b99096feaf17cc931`.

## What crosses the boundary

```text
pull one size → reserve byte + item credits → fill borrowed slice
    → parallel SHA-1 → first occurrence in input order
                         ├─ new → parallel zlib ─┐
                         └─ hit → skip payload ─┴→ commit in input order → release
```

- [Source.cs](Source.cs) supplies the next length, then fills a single borrowed slice. File reads and commits are synchronous. They run on the coordinator and must return for cancellation to progress.
- [Pipeline.cs](Pipeline.cs) owns the FIFO, index and two shared limits. One coordinator applies the index decision in ordinal order even when hashes finish out of order. SHA and compression tasks share one semaphore. A worker never holds a permit while waiting for another worker. The DOP cap covers kernel calls. The coordinator can produce and commit concurrently. It is not a CPU quota.
- [Kernel.cs](Kernel.cs) exposes fixed-size hashes, capped compression and a non-escaping record view. A hit points at the earliest identical digest. For parity with these fixtures, SHA-1 alone defines identity. This is unsuitable for storing arbitrary or adversarial content. No archive is written. The sink consumes every packed byte and reports its own framed SHA-256. Compressed bytes may differ across zlib implementations.
- [Program.cs](Program.cs) contains a direct serial loop over the same source, kernels, index and sink. `--serial` uses neither worker tasks nor queued chunks. `--workers 1` keeps the pipeline and its overhead.

### Resource and failure contract

For length `n`, reserve `n + 20 + (n + floor(n/8) + 128)` bytes before filling input. The last term is a hard output limit for a non-expandable stream. An overrun fails. The circular arena also charges the unused tail when wrapping. Admission requires both a free item and enough space for the entire charge including padding. Each lease occupies one consecutive region of the logical FIFO. Returning only the oldest charge preserves that invariant. Even a completed later chunk holds its reservation until commit. Therefore the sum of outstanding charges never exceeds the arena, and no worker needs more payload space to finish.

Defaults are `--bytes 262144 --window 16 --workers 2 --keys 8192`. Maximums are 64 MiB, 4,096 items, 64 workers and 1,000,000 distinct keys. A chunk must be 1 byte through 8 MiB and fit the configured arena. The exact index rejects exhaustion instead of silently evicting earlier keys. This bounds payload storage, in-flight jobs and index entries separately. It does **not** cap process RSS. Tasks, dictionary capacity, file buffers, managed runtime and native codec state are additional costs.

Worker faults wake a blocked coordinator. Cancellation stops further admission once observed, cancels queued work and awaits callbacks and every admitted task before discarding the arena. Running synchronous kernels finish cooperatively at a stage boundary. Already committed records remain visible. Later failures are observed and combined with the primary failure. A sink must define its own atomicity if it can fail partway through a record. The token belongs to the library-shaped pipeline API. The CLI runs finite inputs and does not install a signal handler.

[Checks.cs](Checks.cs) independently inflates literals, checks earliest owners against raw bytes, holds the first compression open, exercises exact and fragmented wraps, compares serial digests and checks truncated input, key exhaustion, failing sinks, canceled cleanup and a later worker fault while the head is blocked. The 30-second test guard detects stalls. No sleep determines correctness.

## Measure two distinct scopes

**A — matched replay kernels.** Use generated raw data plus a decision trace from the Dedup workers. The 29-byte records contain little-endian unsigned 64-bit length, literal flag (1 for new, 0 for hit), then 20 SHA-1 bytes. Only lengths drive the pipeline. It recomputes hashes and decisions from the input, then compares the complete ordered digest with the trace. This excludes boundary discovery and archive writing. It compares the three host variants within this experiment. Upstream Dedup timings cover different work.

```sh
dotnet tmp/streaming/app/Streaming.dll --replay tmp/traces/mixed.dat tmp/traces/pthreads-mixed.trace --workers 2 --samples 7
python3 Benchmarks/Streaming/measure.py --traces tmp/traces > tmp/streaming/evidence.json
```

For the optional suite, put `mixed.dat`, `unique.dat`, `zeros.dat` and `{serial,pthreads}-{mixed,unique,zeros}.trace` in one directory. The raw controls are SHAKE256 of ASCII `dedup-r19` (first MiB repeated eight times, first eight MiB once) and 65,536 zero bytes. Use the Dedup encoder's `encode --cuts serial|pthreads --input FILE --output ARCHIVE --trace TRACE` to generate compatible traces. Keep cut modes distinct. The measurement script independently checks every raw hash, first-use flag and input length before timing. This offline audit may materialize fixtures. It is outside the bounded host.

**B — synthetic application.** The default workload runs generator through digest sink. For process measurements including startup and exit, use the [shared harness](../Harness/) after building.

```sh
python3 Benchmarks/Harness/run.py --name streaming --track B --variant stream2 \
  --source 9b6188d --input generated-v1 --workers 2 --warmup 1 --repeat 5 \
  --units 1024 --unit chunks --metrics-key metrics --artifact tmp/streaming/app/Streaming.dll \
  --expect-json '{"ok":true,"decisionSha256":"d8250649904e8d7eb4eff90ec3429f6a441b8d8f43c1aa4b99096feaf17cc931"}' \
  --out tmp/streaming/harness.json -- dotnet tmp/streaming/app/Streaming.dll --workers 2
```

### Exploratory observations

The first pass ran under contention on macOS Arm64 with SDK 10.0.302, runtime 10.0.10 and `DOTNET_PROCESSOR_COUNT=2`. Each variant ran once to warm up, then seven times in-process. Medians below include arena creation, source generation or reads, kernels and ordered digest finalization. Process launch, opening files, prehashing the oracle and JSON output are excluded. Counters are from the last run. Stalls count admission attempts requiring a commit, not time blocked. These are diagnostic samples with fixed variant order and no affinity.

| Scope and cuts | Hashes | Skips | Serial ms | One worker ms | Two workers ms |
|---|---:|---:|---:|---:|---:|
| A serial mixed | 2048 | 0 | 93.55 | 105.45 | 50.42 |
| A pthreads mixed | 2011 | 1501 | 27.17 | 31.19 | 16.00 |
| A serial unique | 2013 | 0 | 92.64 | 106.87 | 50.44 |
| A pthreads unique | 1993 | 0 | 91.55 | 96.48 | 47.21 |
| A serial zeros | 2048 | 2047 | 1.02 | 2.34 | 1.66 |
| A pthreads zeros | 2048 | 2047 | 1.03 | 1.25 | 1.26 |
| B generated-v1 | 1024 | 256 | 65.72 | 57.20 | 44.63 |

For B the separate five-process harness median was 111.61 ms with a median peak RSS of 57,098,240 bytes. Charged arena bytes peaked at 262,116. Different boundaries changed the amount of work on the same mixed bytes. The 32-byte zero chunks made almost every compression unnecessary, yet still scheduled 2,048 hash jobs. Test coalescing adjacent tiny hash jobs before tuning pool size. Report skipped work separately from parallel speedup.

## Implications for the language and BCL

The missing reusable contract is a pull stream with a size announcement, a scoped immutable borrow, a bounded transform, an ordinal state transition, a conditional producer and a draining ordered sink. Keep admission credits distinct from semantic success and output order. An unordered insert can choose the wrong duplicate owner. A worker-count limit alone cannot bound completed output behind a slow prefix. Use shared physical permits across stages and preserve logical ordinals through batching. A production implementation also needs an index spill or rejection policy, cancellation-aware I/O, incremental hash and codec APIs, and explicit collision handling. For filesystem discovery, keep stable file identity separate from path aliases and expose range reads so eliminated candidates need no further I/O.

## Attribution

Original C# and Python for this experiment. No upstream code, binaries, traces or datasets are vendored. The decision convention follows the team's generated controls for [PARSEC Dedup at 9484e00](https://github.com/cirosantilli/parsec-benchmark/tree/9484e00b731815533b0014c5db8615865cafa8c0/pkgs/kernels/dedup). See [DedupReference](../DedupReference/) for upstream provenance and applicable licenses if building that separate reference. This directory uses the installed .NET BCL and optional Python standard library under their respective licenses.
