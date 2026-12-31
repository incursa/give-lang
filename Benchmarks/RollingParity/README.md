# Rolling Dedup parity

Run from the repository root with Python 3.10+ (standard library), .NET 10
and the [Dedup prerequisites](../Dedup/README.md).

```sh
sh Benchmarks/Dedup/run.sh build
python3 Benchmarks/RollingParity/check.py
```

Use `--dll PATH` for another complete Dedup build. The suite launches one
CLI at a time, writes a fresh `tmp/rolling-parity-*/evidence.json` and exits
nonzero on disagreement or a 60-second per-process timeout. Each subprocess
gets its own temporary folder. All inputs are generated locally.

The matrix covers seven cases, five schedules (`window`, `rolling`, `owned`,
`adaptive`, `cooperative`) and three worker limits (1, 2, 8). Each invocation specifies
`--mode cil` and sets `DOTNET_PROCESSOR_COUNT` to the worker limit. One extra
encode omits the schedule to check the window default. An invalid schedule
must fail without publishing output.

- [StreamParity](../StreamParity/check.py) supplies the empty, one-slot,
  late-repeat and 8 MiB boundary streams. A nine-slot case mixes short and
  long chunks with delayed repeats to exercise slot reuse and a one-byte tail.
- The generated zeros and mixed controls use [pinned decision hashes](../DedupReference/run.py)
  for serial and pthreads cuts respectively. No native executable or downloaded
  dataset is needed.
- The first window trace must match its fixture hash. The oracle checks
  lengths, ordinal ownership, fingerprints and decoded archive records. All
  other variants must emit identical archive and trace bytes. The CLI's
  hashes, counts, compression skips and unchanged input are checked on every run.
  Rolling inline and dispatched kernel counts must sum to one projection per
  chunk plus one transform per distinct chunk.

Window peaks follow exact batch boundaries. Rolling batch counts use the
ceiling of chunks divided by the window size. The boundary case has 589
chunks and a 4,096-item limit, so the window schedule reports two batches
while each rolling schedule reports one.

For rolling memory checks, ordered admission and release make the live
ordinals contiguous. A sliding scan checks whether each reported peak can
occur in a contiguous slice respecting all reported maxima, the raw limit
and worst-case admission credit. Owned, adaptive and cooperative modes charge the pooled
input bucket. Peaks may occur at different times. Five negative controls
challenge the checks with impossible telemetry.

This is a black-box correctness check. The evidence records queued helpers
without requiring any particular count. It cannot establish actual overlap,
transient allocation, cancellation behavior or throughput. Direct runtime
tests are needed for callback timing and drain guarantees.
