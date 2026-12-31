# Where Dedup spends its time

**Diagnostic only.** This separate .NET 10 project links the current [Dedup](../Dedup/) Rabin iterator, buffer providers, index and codec, then builds its real `Rules.msf` stream export. No runtime or production source changes are required. The probes add clock reads, interlocked sample writes and wait notifications which can influence scheduling. Use the [ROI measurements](../RoiAudit/) for performance comparisons.

From the repository root on LP64 macOS or Linux with Python 3.10+, the .NET 10 SDK and system zlib, run

```sh
sh Benchmarks/DedupProfile/run.sh check
sh Benchmarks/DedupProfile/run.sh --workers 1 8 --repeat 5 --out tmp/profile.json
```

The first command covers empty, one-byte, short-tail and all-duplicate inputs across five schedules. It also corrupts two interval summaries to test rejection. The second uses **generated** mixed, aligned and unique data from [the shared control generator](../Dedup/measure.py). Default cuts are `pthreads` with a window of 64. Defaults for workers, schedules and repeats are 8, `adaptive cooperative` and 3. For an additional native archive check, point `--reference` at a trusted [DedupReference](../DedupReference/) build with `roi-build.json` and `bin/{serial,pthreads}-roi`.

```sh
sh Benchmarks/DedupProfile/run.sh --reference tmp/dedup-reference --workers 1 8 --repeat 5 --out tmp/native-profile.json
sh Benchmarks/DedupProfile/run.sh --cuts serial --schedule window owned rolling --repeat 1
```

Use a fresh output path or omit it to print JSON. Build and temporary data stay under `tmp/dedup-profile`. Every configuration gets a separate process, one warmup pair and alternating pairs of plain and profiled CIL executions. Both preload input and preallocate a private index, then time output open through close. The plain path calls `Pipeline.Execute` with no observation callback. The diagnostic path wraps only the providers and iterator, invoking the same generated `Rules.EncodeOwned` or `Rules.EncodeStream` and runtime schedule. A separate one-worker C# window control supplies lengths for observation boundaries. That control must decode losslessly and match the pinned decision digest. Every warmup and timed archive must match the control byte for byte. Native mode additionally validates the pinned revision and binary hash and compares output SHA-256.

## Reading each sample

* `all`, `head`, `tail` and `eighths` partition the same execution at ordered decisions. The head ends after the last chunk ending within the first quarter of raw bytes. The tail continues through file close. Each eighth uses the corresponding byte threshold. Counts and end offsets are cumulative in `through_chunk` and `through_byte`. Literal counts are local. Read-ahead and in-flight work can cross boundaries.
* `last_literal_chunk` and `literal_98_chunk` are one-based first-occurrence decision positions, with matching elapsed milliseconds. The latter marks the first decision reaching 98% of literal count rounded up. These milestones do not imply that compression or output has finished.
* `scan_ms` covers serial source `MoveNext`, including read-ahead, Rabin scanning, chunk allocation or pooling and copies. `scan_unoverlapped_ms` removes the union of SHA-1 and deflate intervals from that time. It quantifies exposed scanning. It cannot predict the exact benefit of a faster scanner.
* `project_ms`, `decide_ms`, `deflate_ms` and `commit_ms` measure SHA-1, first-occurrence lookup/insertion, zlib and ordered record writes. Intervals are clipped to each segment. Concurrent work adds across threads and can exceed wall time. `callback_lanes` divides aggregate callback and scan wall time by elapsed time. `cpu_cores` uses the independent process CPU clock divided by elapsed time and includes scheduling, GC and other runtime work.
* `observed_wait_ms` times coordinator wait-handle notifications forwarded unchanged to the platform through a scoped synchronization context. This includes waits outside the rolling pump and misses spinning, unreported blocking and helper waits. The whole-run `wait_ms` comes directly from the rolling runtime's coordinator wait counter. Window execution exposes no such counter and reports null. `coordinator_other_ms` is wall time outside the five measured callbacks on the coordinator, including scheduling and file setup. Wait time can overlap other measurements.
* Validation checks segment sums, bounds, literal counts and the absence of overlap at one worker. It imposes no performance thresholds. The runner retains the trace lengths and per-call timestamps in memory, so its memory usage is diagnostic too.

## What the generated controls show

In a five-pair arm64 macOS run at snapshot `452d46b` before the block scanner change, with pthreads cuts and eight requested workers, the median adaptive results were

| Input | Literals in head / tail | Tail wall (ms) | Tail CPU cores | Tail scan (ms) | Scan without a concurrent kernel (ms) |
| --- | ---: | ---: | ---: | ---: | ---: |
| Mixed | 502 / 8 | 16.06 | 1.08 | 13.19 | 12.89 |
| Aligned | 240 / 1,307 | 27.17 | 3.40 | 14.36 | 2.70 |
| Unique | 488 / 1,505 | 28.01 | 3.69 | 14.43 | 0.76 |

Mixed reached 98% of its literals at chunk 500, yet chunk 2,011 of 2,011 was also a first occurrence. Its adaptive head fell from 28.12 ms with one worker to 9.54 ms with eight. The tail barely changed, from 16.37 to 16.06 ms. Median rolling coordinator wait for the entire run was 0.048 ms. With just eight tail compressions there was little work to overlap the serial scan. Cooperative execution showed the same pattern, with 12.83 ms of exposed tail scanning. This explains limited managed scaling on this input. A causal attribution of a native-versus-managed gap also requires measurements inside the native stages.
