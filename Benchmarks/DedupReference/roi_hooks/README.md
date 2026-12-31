# Native Dedup region of interest

Build from the repository root with the [reference prerequisites](../README.md). The build uses the existing pinned package cache in `tmp/dedup-reference/git` or the reference fetch helper when needed. Only the build command is needed to create the two instrumented binaries.

```sh
python3 Benchmarks/DedupReference/roi.py
```

The following optional checks also build the ordinary reference and generate its controls. They compare the same variant with and without hooks byte for byte, check the decision digests, parse every record, decode using native Dedup and require exactly one correctly framed stderr line per successful instrumented process. They exercise serial at 1 and pthreads at 1 and 2 on both the 64 KiB zero control and the 8 MiB repeated control.

```sh
python3 Benchmarks/DedupReference/run.py prepare --generated-only
python3 Benchmarks/DedupReference/roi_hooks/check.py > tmp/roi-check.json
cd tmp/dedup-reference
bin/serial-roi -c -p -t 1 -i inputs/mixed.dat -o serial.ddp
bin/pthreads-roi -c -p -t 2 -i inputs/mixed.dat -o parallel.ddp
```

Each successful encode emits one line to stderr, formatted as `MONAD_ROI {"wall_ns":123,"cpu_ns":456}` with measured integers. Keep stderr separate from the ordinary PARSEC banner on stdout. A separate `-u` decode has its own ROI line. Check the exit code and archive before using any sample. The build manifest is `tmp/dedup-reference/roi-build.json`.

## Boundaries

The build sets `ENABLE_PARSEC_HOOKS` on the [pinned Dedup source](https://github.com/cirosantilli/parsec-benchmark/tree/9484e00b731815533b0014c5db8615865cafa8c0/pkgs/kernels/dedup/src). Our small C adapter implements the Dedup subset of the [PARSEC Hooks interface](https://github.com/cirosantilli/parsec-benchmark/blob/9484e00b731815533b0014c5db8615865cafa8c0/pkgs/libs/hooks/src/include/hooks.h). The original call sites define both edges. The Darwin pthread build retains the reference's mutex fallback. See the [reference notices](../README.md#attribution) for licensing.

- [Serial](https://github.com/cirosantilli/parsec-benchmark/blob/9484e00b731815533b0014c5db8615865cafa8c0/pkgs/kernels/dedup/src/encoder.c#L1561-L1570) measures SerialIntegratedPipeline, including Rabin initialization, chunk and buffer allocation, processing, output open, writes and close.
- [Pthreads](https://github.com/cirosantilli/parsec-benchmark/blob/9484e00b731815533b0014c5db8615865cafa8c0/pkgs/kernels/dedup/src/encoder.c#L1474-L1525) measures from before the first pthread creation through the last join. With N workers per parallel stage there are 3N+2 pipeline threads. The two-level partitioner can change the work relative to serial. Compare decisions before interpreting a timing ratio.
- Both exclude process startup, input open and `-p` preload, creation of the deduplication table with requested capacity 65,536, buffer subsystem setup, initial interstage queue allocation, final queue and table teardown, statistics reporting and process exit. Pipeline-local allocations remain inside. Omitting `-p` moves input reads into the measured region.

Wall time uses CLOCK_MONOTONIC. Process CPU uses CLOCK_PROCESS_CPUTIME_ID across all threads and can exceed wall time. The wall reads bracket the CPU reads. Units are nanoseconds, subject to host clock resolution. The adapter emits the line at benchmark end, after the ROI has closed. No digest calculation, extra event logging or independent process timer enters the ROI.
