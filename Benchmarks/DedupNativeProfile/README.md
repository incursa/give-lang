# Does fine chunking outlast compression in PARSEC Dedup?

**It can, but it did not on mixed or unique.** Both fine workers scanned at the same time. On those two inputs the final compression happened later, followed by ordered writes. A generated control with exactly 20 unique chunks showed the opposite ordering. Changing just the last bit removed that behavior.

## Run

From the root, use the [Dedup reference prerequisites](../DedupReference/README.md). With the pinned source cache and `pthreads-roi` already prepared, run

```sh
python3 Benchmarks/DedupNativeProfile/test_profile.py -v
python3 Benchmarks/DedupNativeProfile/profile_native.py --repeat 9
```

On a fresh checkout first run `python3 Benchmarks/DedupReference/roi.py` to populate the reference cache. The diagnostic reads that cache, compiles two scratch variants with at most two build jobs, and leaves binaries and `results.json` under `tmp/dedup-native-profile/`. A single repetition suffices to check the builds and archives. Scheduling observations vary. No timing threshold is a correctness condition.

## What is measured

The diagnostic checks the SHA-256 of [encoder.c at the pinned revision](https://github.com/cirosantilli/parsec-benchmark/blob/9484e00b731815533b0014c5db8615865cafa8c0/pkgs/kernels/dedup/src/encoder.c) before inserting probes in temporary copies. Both use the same official [ROI calls and Darwin mutex selection](../DedupReference/roi_hooks/README.md) as the reference. See the [reference attribution](../DedupReference/README.md#attribution).

- **stock** preserves the source algorithm. Fragment jumps 2 MiB, then searches for a Rabin cut. Each coarse segment goes to one refiner. FragmentRefine dequeues up to 10,000 segments at once from a shared queue. Each fine cut restarts the 32-byte Rabin scan with mask 0xfff and the original zero initialization argument. The outgoing table is the identity. Each resulting chunk gets a SHA-1 lookup, including every repeated chunk.
- **fetch-one** changes only the dequeue limit at encoder.c line 651 to one. This tests load distribution without changing work or the 20-item buffers downstream. Both builds run `-c -p -t 2`, giving two refiners, two deduplication workers, two compressors, one fragmenter and one ordered writer.
- Each deduplication worker independently sends unique representatives to compression in groups of 20. It flushes its last partial group only after all refiners have terminated and the shared queue has drained (lines 541–599 and 726–738). Therefore if **either** worker's miss count has a nonzero remainder modulo 20, some compression must follow all fine scans. The script checks this ordering. Duplicate chunks bypass compression. Reorder serializes writes in sequence, waiting for the compressed representative when needed.
- The adapter records CLOCK_MONOTONIC intervals in disjoint worker buffers. It probes Fragment, each refinement dequeue, individual fine rabinseg calls, sub_Deduplicate, sub_Compress and both ordered write_chunk_to_file sites. It exports the events after the ROI. Timestamps in the per-run summaries use the earlier of fragment start and first refinement dequeue as zero. Lane sums include descheduling and blocking within instrumented calls. The writer probe includes waiting, so it cannot attribute time specifically to disk latency.
- Fine overlap is the intersection of the two workers' individual scan intervals. Post-compression overlap clips both interval lists to the time after the last sub_Compress return. Fine-with-compression intersects the unions of all fine and compression intervals. These are wall-time overlaps, with no claim of simultaneous CPU residency. Counts after compression use strictly later completion timestamps. Nanosecond units do not guarantee nanosecond resolution.
- Each case first runs the reference without stage probes. The Python parser checks the entire decoded stream and the expected ordered decision digest. Every diagnostic archive must be byte-identical to that reference. The trace checks coverage of all input bytes, coarse segments, chunks, lookups, unique compressions and writes. The trace buffers support only this two-worker experiment, up to 8,192 events per worker per stage.

## Controls and observations

The three [existing generated controls](../DedupReference/README.md#data-and-measured-checks) use the same SHAKE256 stream. The two new generated controls exercise a tempting shortcut of assuming the remainder of a repeated file must be redundant. **batch20** concatenates the first 18 complete serial chunks from unique, chunk 1021 and 347 copies of chunk 41 (zero-based). This fills 2 MiB plus one 5,797-byte chunk. Four copies of this coarse segment yield 1,464 fine chunks and 20 literals. **late21** toggles the last bit and retains the same boundaries and size, but requires a 21st literal. No probe or encoder branches on the input identity.

Exploratory Darwin arm64 run with Apple clang 21.0.0. Nine processes per case and variant, alternating order, all 90 archives identical to their respective references. Medians in milliseconds for stock. Each stage column is its last recorded completion relative to the trace origin. Overlap columns measure duration.

| Input | Fine end | Lookup end | Compress end | Write end | Two fine scans | Two scans after compression | Runs with overlap after compression |
|---|---:|---:|---:|---:|---:|---:|---:|
| mixed | 14.535 | 14.592 | 14.752 | 21.800 | 4.547 | 0 | 0/9 |
| unique | 14.633 | 14.712 | 48.972 | 50.227 | 4.417 | 0 | 0/9 |
| aligned | 10.563 | 10.672 | 38.275 | 44.379 | 8.481 | 0 | 0/9 |
| batch20 | 14.275 | 14.411 | 2.189 | 14.714 | 4.375 | 3.011 | 6/9 |
| late21 | 14.527 | 14.658 | 14.734 | 15.213 | 4.396 | 0 | 0/9 |

On mixed, fine scanning and compression overlapped for a median 11.815 ms. After the last compression a median 1,511 writes completed over 6.901 ms. Unique had 33 writes over 0.634 ms. These are medians of per-run measurements, so subtracting separate column medians need not reproduce them.

Fetching one segment at a time split the four mixed and unique segments evenly in every run. Median two-refiner overlap grew to 8.735 and 8.657 ms respectively, while median ROI moved from 21.978 to 22.159 ms on mixed and from 50.319 to 52.771 ms on unique. This experiment supports no general speedup claim. On batch20 the 20 misses sometimes split across workers, forcing partial batches. Stock showed post-compression overlap in all six runs with no partial batches and none in the three split runs. Fetch-one showed it in eight of nine. Instrumentation and host contention can change queue races, and the diagnostic includes no managed-side measurements.
