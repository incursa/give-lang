# Rust and Rayon CPU references

This is a synthetic **A** comparison. Every pair asks for two independent
xorshift32 chains and a wrapping add. The batch variants measure throughput
with extra output work, so compare them only with each other. There is no
**B** whole application here. These results say nothing about Task Bench,
Dedup or fclones performance.

## Run

From the repository root with Rust 1.80 or newer and Python 3.10+ for the sweep.
Cargo downloads the locked public crates on the first build.

```sh
export CARGO_TARGET_DIR="$PWD/tmp/rayon-target"
cargo build --release --locked -j 2 --manifest-path Benchmarks/Rayon/Cargo.toml
bin="$CARGO_TARGET_DIR/release/rust-rayon"
"$bin" 8000000 11 2
"$bin" 8000000 11 1 seq
"$bin" 8000000 11 1 fused
"$bin" 8000000 11 2 dispatch
"$bin" 8000000 11 2 probe
"$bin" 256 21 2 batch-rayon 128 8 reuse
```

The first three arguments are rounds **per chain** (u32 including zero),
measured repetitions (1–1,000,000) and workers (1–256). Use one worker for
scalar modes. A two-chain pair has no use for a third compute worker. The
optional fourth argument selects the following behavior.

| Mode | Work inside each timing interval |
| --- | --- |
| `seq` | Complete the left chain, then the right chain, then add. |
| `fused` | Interleave both chains in one serial loop, then add. This exposes independent instructions to the processor and compiler. |
| `rayon` (default) | Enter the pool once outside all samples. Run one `rayon::join` and add per sample. |
| `dispatch` | Time the caller's round trip through `pool.install` as well as the join and add. |
| `batch-seq`, `batch-rayon` | Fill disjoint chunks of a u32 output slice with fused pairs, then sum the slice serially with wrapping addition. |
| `probe` | Separate diagnostic without latency samples. Count migrated right arms, distinct worker pairs and intersecting wall intervals. |

Batch modes require three more arguments, pair count, pairs per chunk (each
1–16,777,216) and either `reuse` or `fresh`. Reuse allocates the output once
before warmup. Fresh creates a zero-initialized vector and drops it within
each sample. The logical output is four bytes per pair. No input arrays are
copied. A compiler or allocator can change the actual allocation and zeroing
cost. Chunks are iterator items, and multiple chunks may share a scheduled
job. One chunk leaves no parallel work to steal.

## Correctness and timing

[The kernel](src/kernel.rs) starts from 123456789 and 987654321 for every pair.
Each step applies XOR with the current value shifted left 13, right 17, then
left 5. Rust u32 discards shifted-out bits and zero-fills the right shift.
At 8,000,000 rounds the final values are 2190678960 and 728102442, giving
**2918781402**. At two rounds their sum overflows to **22384513**.

```sh
cargo test --release --locked -j 2 --manifest-path Benchmarks/Rayon/Cargo.toml
python3 Benchmarks/Rayon/sweep.py "$bin" > tmp/rayon-warm.json
```

The Rust tests check both arms, wrapping, zero work, uneven and oversized
chunks, untouched guard elements, worker limits, argument errors and warmup
counts. The sweep computes an independent Python oracle using integer
multiplication, division and modulus. It checks each process's JSON, including
the per-pair value and batch checksum, and emits all raw nanoseconds, median,
nearest-rank p95, run order, compiler on PATH and source and binary digests.
It shuffles cases with a fixed seed. Run on an idle host and repeat the sweep
before inferring a crossover. The p95 of eleven observations is their maximum.

Each timing mode emits one JSON object. Three warmups precede the samples.
Each repetition consumes opaque rounds and a result via `black_box`. Every
warmup and sample must agree. A separate sequential pair after measurement
checks the expected checksum, the sum modulo 2^32 for **one** sample.
`metrics.logical_chains` counts measured chains across repetitions. Both
arms are unconditional, so skipped and cancelled counts are zero by design.
Timers include the optimization barriers and any preemption. Very small
durations may be quantized to zero. Pool creation, starting all workers,
validation and JSON serialization are outside these intervals.

For process CPU, peak RSS and end-to-end wall time use the common harness
in an integrated checkout. These times include startup, warmups, measured
repetitions, the validation pair and teardown. Keep them separate from
`samples_ns`.

```sh
python3 Benchmarks/Harness/run.py --name xorshift32 --track A --variant rust-rayon \
  --source 9b6188d-plus-rayon --input pair-8m --workers 2 --version-cmd 'rustc -vV' \
  --warmup 1 --repeat 5 --out tmp/rayon-process.json --metrics-key metrics \
  --expect-json '{"rounds":8000000,"pair":2918781402,"checksum":2918781402,"reps":11,"workers":2,"mode":"rayon"}' \
  -- "$bin" 8000000 11 2 rayon
```

## Scheduling and attribution

All workload logic, explicit concurrency choices and validation are host Rust
or Python. There is no MonadSharp source, plan, compiler scheduling or BCL
work in these measurements. The crate forbids unsafe code in its own sources.
Each parallel process creates one fixed private pool. The caller waits outside
the pool. The serial variants create no pool.

[Rayon's join](https://docs.rs/rayon/1.12.0/rayon/fn.join.html) runs the left
arm locally and offers the right to another worker. The
[pinned implementation](https://docs.rs/crate/rayon-core/1.13.0/source/src/join/mod.rs)
uses a stack job and can reclaim it locally. The diagnostic invokes
`join_context` from inside the pool and records migration directly. It includes
extra clock and worker queries, with no warmup. Wall overlap can include
descheduling. Compare process CPU with wall time for independent evidence of
multicore utilization. Exact internal job counts, allocator traffic, queue
waits, cache misses and hardware cycles are unmeasured.

[Rayon](https://github.com/rayon-rs/rayon) 1.12.0, rayon-core 1.13.0,
Crossbeam deque, epoch and utils, and either are all MIT OR Apache-2.0.
[Cargo.lock](Cargo.lock) pins versions and checksums. No dependency code or
upstream benchmark source is redistributed.

## Exploratory observations

On one shared Apple M4 Pro (macOS 27.2.1, Rust 1.90.0, LLVM 20.1.8, arm64),
the median for 8,000,000 rounds per arm depended heavily on code generation.
Each warm median uses 11 samples. Process medians use five fresh launches
after a discarded launch, each with the same three warmups and 11 samples.

| Build and mode | Workers | Warm pair ms | Process wall ms | Process CPU ms |
| --- | ---: | ---: | ---: | ---: |
| Release seq | 1 | 24.842 | 376.3 | 374.5 |
| Release fused | 1 | 24.998 | 375.0 | 373.3 |
| Release rayon | 2 | 12.361 | 205.6 | 377.9 |
| Release dispatch | 2 | 12.545 | 203.1 | 375.3 |
| SLP disabled, fused | 1 | 13.368 | 206.0 | 204.2 |
| SLP disabled, rayon | 2 | 13.481 | 200.6 | 370.6 |

To reproduce the compiler control, change only this crate's code generation.

```sh
CARGO_TARGET_DIR="$PWD/tmp/rayon-scalar" cargo rustc --release --locked -j 2 \
  --manifest-path Benchmarks/Rayon/Cargo.toml -- -C no-vectorize-slp
python3 Benchmarks/Rayon/sweep.py tmp/rayon-scalar/release/rust-rayon > tmp/rayon-no-slp.json
```

On this host `otool -tV` showed alternating two-lane shifts and XORs in the
default fused loop. With SLP disabled it showed independent scalar registers
using XOR with a shifted operand. This explains why the scalar control matters.
The apparent twofold gain against separate chains largely vanished against
that control. Other workloads and targets need their own measurements.

* The release probe observed 11 of 11 right arms migrate and overlap at 8M
  with two workers, zero with one. At 1,000 rounds per arm a resident join
  took 1.875 μs versus 9.750 μs with dispatch and 3.000 μs for scalar seq.
  Pool entry cost can change the decision to fork.
* For 128 pairs of 256 rounds, two-worker batches with 8 pairs per chunk took
  45.792 μs versus 88.958 μs with a single chunk. For a 1 MiB output with one
  round per chain and 1,024 pairs per chunk, reuse took 110.666 μs versus
  115.083 μs fresh. The small difference needs replication under controlled load.
* For MonadSharp, expose unsigned shifts, wrapping arithmetic and loop bodies
  to optimization. Preserve the option to interleave chains before choosing
  a fork. Represent disjoint writable ranges and bounded reuse in library
  contracts. A trace should separate scheduling, migration, actual intervals
  and pool entry. A graph edge count alone cannot predict useful CPU overlap.
