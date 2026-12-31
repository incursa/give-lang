# Dedup streaming parity

This Python 3.10+ standard-library check drives the real Track B encoder in fresh
processes. It compares the generated CIL stream with the handwritten C# control.
Both use the same scheduler and host Rabin, SHA-1, dictionary, zlib and file I/O.
For a quick test, run from the repository root with .NET 10 and the
[Dedup prerequisites](../Dedup/README.md).

```sh
sh Benchmarks/Dedup/run.sh build
python3 Benchmarks/StreamParity/check.py
```

The default checks 12 synthetic cases in both modes. For the historical comparison,
build the same command in a separate clean source snapshot at `0fa9bd4`. Keep
its complete `tmp/dedup/bin` folder together. For native controls, use an existing
trusted [DedupReference](../DedupReference/README.md) preparation, or run
`python3 Benchmarks/DedupReference/run.py prepare` per its build instructions.
Then run this command, substituting the path to the archived build.

```sh
python3 Benchmarks/StreamParity/check.py \
  --baseline ../archive/tmp/dedup/bin/Dedup.dll \
  --reference tmp/dedup-reference --repeat 4
```

Both comparisons are optional. Use `--candidate PATH` to select a different
streaming Dedup.dll. The suite prints the path of a fresh
`tmp/stream-parity-*/evidence.json` and exits nonzero on disagreement.
The full command runs 104 managed encodes and 19 native encodes. Input and
output files live in fresh per-case temporary directories.

## What the cases detect

- An empty managed stream, a single byte, an uneven sequence of mixed work,
  a one-slot replay, and repeats after 147 distinct chunks exercise ordinal
  ownership and retention of the index across windows.
- The zlib bound crosses a pool bucket between 8,176 and 8,177 input bytes.
  Windows of 32,767 and 32,768 bytes straddle the second scheduler lane.
- Three streams reach 8 MiB minus one byte, exactly 8 MiB, and 8 MiB plus
  one byte on chunk 586. The expected peak counts are 587, 586 and 586.
  The suite reconstructs batches from item and raw limits. It checks exact
  peak reservations including skipped transforms and verifies that a worst-case
  next item would fit before each admission. These fixtures do not force a
  128 MiB budget rejection. Reserved capacity excludes provider state and
  measures a different quantity from process memory or total managed allocations.
- With `--reference`, the suite checks the pinned revision and binary hashes,
  then uses only the generated zeros, aligned, unique and mixed controls under
  each of the serial and pthreads cut policies. It compares exact native archive
  bytes for every nonempty case. This requires compatible zlib builds and the
  little-endian LP64 reference format. No official benchmark inputs are used.

Synthetic traces come from rearranged complete anchors cut with the existing
[AppChecks oracle](../AppChecks/dedup.py). Each record commits to length,
first occurrence by raw bytes, and SHA-1. The parser also checks every archive
record against the source. Five deliberately broken traces check the oracle
against reordered records, repeated literals, a missing tail, truncation and
a bad fingerprint. The reference controls use the policy-specific golden
trace hashes in DedupReference. The checks bound queued helpers by actual
demand and grain, allowing a smaller grant. They cannot demonstrate every
schedule, callback ordering inside a batch, or transient memory use.

## Interpreting the samples

Only serial aligned and unique repeat. Variant order reverses on alternate
trials. Each invocation sets `DOTNET_PROCESSOR_COUNT=2` and includes a trace.
`process_ns` covers launch through exit including verification. `encode_ns`
converts the CLI's encode ticks using its reported frequency. `allocated_bytes`
is its managed allocation delta around encoding. Neither native runtime nor
kernel-only throughput is compared here. Medians describe exploratory
first-call runs with startup, cache and machine contention. Use the archived
and current C# results alongside CIL to separate common pipeline changes from
the cost of calling a generated decision.

## Worker limits and CPU cost

After running the [full native matrix](../Dedup/README.md), keep the same
build and reference inputs. Run this sweep alone from the checkout root.

```sh
python3 -B Benchmarks/StreamParity/scale.py tmp/dedup-native.json --out tmp/scale.json
```

Each block shuffles the unique, aligned, zeros and PARSEC simdev cases
across worker limits 1, 2, 4, 8 and the default (omit the flag). The
default is the processor count visible to .NET, capped at 256. Use
`--repeat N` to change the default of five blocks. All use serial cuts
and fresh CIL processes with no optional decision file. A changed DLL,
input, output, decision digest, work count or reservation invalidates the
comparison. The report pins the source matrix by SHA-256. It retains both
encode and process times, CPU time, memory counters, peak occupied lanes
and queued helpers. Compare CPU cost alongside elapsed time. Peak lanes
include work around each kernel and cannot establish core residency.

## Compare the stream policies

After `python3 Benchmarks/DedupReference/run.py prepare` and `sh Benchmarks/Dedup/run.sh build` run

```sh
python3 -B Benchmarks/StreamParity/rolling.py --repeat 5 --workers 2 8 > tmp/comparison.json
```

The driver shuffles fresh-process runs within each block using seed 21. All four CIL schedules and the pinned native pthreads executable use matching two-level cuts. Each archive must exactly match the native control, and each managed result must match the pinned decisions, compression count and total chunks. Inputs are the PARSEC simdev file and generated unique, mixed and zero controls from [DedupReference](../DedupReference/). See that project for source and licensing.

Use `encode_ns` for managed open-through-close comparisons. Native `-p -t 2` preloads input and uses eight pipeline threads. Both process timers include startup, and only the managed process also performs full reconstruction and verification. Treat these as separate boundaries. Filesystem caches and machine load are uncontrolled. The JSON retains raw samples, tool versions and artifact hashes. For ordinal traces, budget controls and the default schedule run [RollingParity](../RollingParity/).
