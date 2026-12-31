# Independent Dedup timing audit

Read the JSON written by [compare_roi.py](../DedupReference/compare_roi.py). The audit runs no commands from the report, writes no input files and needs only Python 3.10+ with zlib. Run from the repository root.

```sh
python3 -B Benchmarks/RoiAudit/audit.py tmp/round22/roi.json --controls > tmp/round22/audit.json
```

For a short regression after building the uninstrumented reference, hook variants and managed host, use a generated fixture.

```sh
python3 -B Benchmarks/DedupReference/compare_roi.py --cases zeros --repeat 1 --variants native cil-window > tmp/small-roi.json
python3 -B Benchmarks/RoiAudit/audit.py tmp/small-roi.json --controls --artifacts-root .
```

Exit 0 means all declared cases and requested controls passed. Exit 1 reports the first inconsistency. A single measurement is enough for a structural smoke test. Timings remain exploratory. Supply `--artifacts-root .` to rehash the corresponding local scripts, binaries, native adapters and, for AOT, the shared C# host files. Use it only against the exact checkout and build that produced the report. Without it, the checker examines recorded identities and cross-links, and sets `artifacts_rehashed` to false.

## Evidence checks

- Recreate generated inputs from their definitions. For the public PARSEC test and simdev cases, use the pinned files in `tmp/dedup-reference/inputs` or pass `--inputs DIR`. The audit verifies their SHA-256 and never downloads them.
- Independently reconstruct chunks, full SHA-1 keys, first-occurrence tags and zlib payloads in Python. Recompute both the archive SHA-256 and SHA-256 of the ordered length/tag/key records. The two-level policy starts a coarse search 2 MiB into each region before refining it. All comparisons include the exact input length, output length and compression counts. All implementations agreeing with one another is insufficient. Byte reproduction requires compatible zlib output. A mismatch warrants checking the library versions and framing.
- Replay the seed-22 permutation per block over the declared Cartesian product. Each case requires native and CIL-window, one excluded block numbered −1 and complete blocks starting at zero. Check launch arguments, executable basenames, cut policy, worker budget, reported mode, window and raw timer values. An early v1 hook manifest without explicit clock identities receives a warning.
- Check peak lanes, window and charged bytes. A rolling stream accounts for one projection per chunk and one deflate per literal across inline and dispatched counters. Duplicate references skip deflate. The window implementation leaves these particular counters at zero. A queued helper does not demonstrate actual overlap.
- `--controls` mutates independent in-memory copies and requires a specific rejection for each one. Examples include removing preload, substituting thread CPU, moving verification inside the timer, leaking warmups, changing AOT dependencies, missing work and shared corruption of all archive hashes. The number of tests depends on the variants and manifest. A positive control permits aggregate process CPU above elapsed time.

## What the region measures

Both clocks bracket a fresh process's first encoder invocation. The outer timer is monotonic wall time. The inner timer is process-wide CPU across threads. The runner separately measures the child process. It removes the temporary archive after reading, byte-compares with an uninstrumented native encoding, and decodes each output in Python outside both timings.

| Boundary | Native PARSEC | Managed and Native AOT host |
| --- | --- | --- |
| Before | Open and preload input, create table and initialize buffer system and pthread queues | Preload memory stream, construct staged path, index and stream options |
| Included | Serial integrated encoder or thread creation through final join, with output open, header, compression, writes and close | Staged output creation through close, stream execution and drain, host providers, runtime counters and any first-use compilation reached in this interval |
| After | Queue destruction, statistics aggregation, input close and table cleanup | Completeness checks, rename, report formatting and other process cleanup |

The managed stream rule in [Rules.msf](../Dedup/Rules.msf) selects digest, ordered claim, conditional deflate and ordered append. Host C# supplies cutting, storage and codecs. The C# control uses the shared runtime directly. Native `-t 2` creates three pairs of stage workers plus input and reorder threads. The managed budget of eight limits worker lanes. These arrangements have different queue and coordinator costs.

The excluded block may affect caches. It cannot warm JIT code in the next fresh process. `median_outside_ns` is the median of paired process time minus region wall time. This residual includes startup, preload, setup, reporting and exit. Neither this residual nor a comparison to AOT isolates JIT time. Check the runtime-version warning, load, deployment settings and per-case ranges. Disk durability, idle cores, identical allocation strategies and uninstrumented throughput are not established.

## Review and limits

The second pass added checks for the clock pair, builder hash, package Makefile, Darwin mutex fallback and AOT identity. It also verified the medians separately by block. A report records claims about actual launches. A checker cannot authenticate fabricated timers, reconstruct deleted artifacts or discover a completely omitted case that was also removed from the declared inventory. Retain the original experiment plan, binaries, sources and report digest.

The source review used the pinned [PARSEC encoder](https://github.com/cirosantilli/parsec-benchmark/blob/9484e00b731815533b0014c5db8615865cafa8c0/pkgs/kernels/dedup/src/encoder.c#L1355-L1585), [Rabin source](https://github.com/cirosantilli/parsec-benchmark/blob/9484e00b731815533b0014c5db8615865cafa8c0/pkgs/kernels/dedup/src/rabin.c), [native hooks](../DedupReference/roi_hooks/clock.c) and [managed timer](../Dedup/Roi.cs). PARSEC Dedup credits Minlan Yu and Christian Bienia, Princeton University. See [reference provenance and licenses](../DedupReference/README.md) for the BSD-3-Clause suite, bundled SHA implementation, zlib and public fixtures. This directory contains original Python checks and no upstream source or data.

## Offline comparison

Run `python3 -B Benchmarks/RoiAudit/view.py tmp/roi.json -o tmp/roi.html`
after the comparison. The builder verifies the supplied report again against
the input oracle. Switch inputs, cutting policy and clock in the resulting
file. Bars show measured medians, markers show every included sample, and
the expandable list retains launch block order. The scale changes with
the selection. The page stores only summaries, durations, work and hashes.
Use the audit command above for local binary checks and negative controls.
