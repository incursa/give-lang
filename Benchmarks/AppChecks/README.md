# Independent application checks

From the repository root on little-endian 64-bit macOS or Linux with Python 3.10+, .NET 10, zlib and a filesystem supporting hard and symbolic links, run

```sh
python3 Benchmarks/AppChecks/check.py --build
```

This builds the two .NET ports, generates fresh fixtures under `tmp/`, runs both host and generated-CIL modes and prints the path to a new `tmp/appchecks-*/evidence.json`. Omit `--build` to reuse those binaries. No user directory argument is accepted. The file search only runs grouping. No test modifies an existing data set.

For independent upstream comparisons, first prepare the pinned references with the toolchains described in [DedupReference](../DedupReference/) and [FclonesReference](../FclonesReference/). These builds may need network access. The checks themselves use local binaries.

```sh
python3 -B Benchmarks/DedupReference/run.py prepare --generated-only
python3 -B Benchmarks/FclonesReference/build.py
python3 Benchmarks/AppChecks/check.py --target all
```

Use `--app dedup` or `--app fclones` to isolate one application. `--target upstream` requires just its reference build, and `--target self` runs the 13 negative controls alone. Missing binaries, unexpected exits, mismatches and stale reference build hashes fail the run. JSON contains tool and binary fingerprints, generated input identities, checked work counters and per-case results. No elapsed times are compared. The ports contribute 120 cases. A full run adds 15 Dedup and 10 duplicate-discovery reference cases for 145 total (60 kernel and 85 application).

## Boundaries

| Scope | Dedup | Duplicate discovery |
| --- | --- | --- |
| A, kernel | Segmentation, SHA-1 and ordered first-occurrence decisions. No compression. The reference is a local C driver of pinned PARSEC objects with serial cuts. | Discovery through grouping and sorting. The Rust probe calls upstream `group_files` and counts selected progress events. The port checks a second discovery in the same process. |
| B, application | Run encoders, parse archives independently and inspect the port decision sidecar. With both implementations, cross-decode every archive. | Run the upstream Rust grouping CLI or .NET port on the same generated tree. Compare normalized memberships and check file contents and links afterwards. |

These are correctness probes under uncontrolled load. Different serialization, printing, instrumentation and verification work preclude treating them as speed measurements. The A probes cover the same semantic kernel only where input, segmentation or device policy agree. Port-only runs also exercise both cut policies and both suffix thresholds. All fixtures are synthetic, including those processed by upstream programs.

## What the probes distinguish

[dedup.py](dedup.py) uses polynomial long division to predict cuts. The pinned encoder uses a 32-byte window with a zero initialization length for its outgoing-byte table. The pthreads path starts a new coarse search after a 2 MiB jump. Each profile has its own expected decisions. The parser checks literal zlib extent, prior SHA-1 references, bytes, cut positions, first occurrence and end-of-stream. SHA-256 over little-endian length, literal tag and raw SHA-1 records also checks the decision-only kernel. Archive byte identity is recorded separately because equivalent zlib streams can differ.

* The five inputs cover a 31-byte file, repeated zeros with a final byte, nonzero recurring chunks, two equal 69,789-byte chunks crossing the decoder buffer size and a 2,162,689-byte coarse-boundary case. The last case yields 526 serial chunks and 528 pthreads chunks.
* Width/window pairs are 1/1 and 2/7. The [bounded stream runtime](../../Experiments/Runtime/OrderedStream.cs) schedules both maps and orders the two effects. The host owns segmentation, SHA-1, the shared table, zlib and file I/O. [Dedup rules](../Dedup/Rules.msf) dispatch providers, classify a chunk and gate compression. A duplicate avoids deflation. It still needs a fingerprint and lookup. Batches and peak buffered bytes are checked against the independent cuts. The 8 MiB batch cap is never reached.

[files.py](files.py) determines duplicate membership from literal bytes of distinct generated files. Its separate work model counts prefix, suffix and full reads by physical file and predicts filters and skipped stages per size bucket. The five trees cover threshold neighbors, no matches, reversed ends, multiple groups in one bucket and aliases. A lone hard-linked file is one physical copy. An alias joins a group when an independent matching file exists. The alias fixture has two physical copies with three names. Upstream reports two redundant paths even though only one physical copy is redundant. The selected flags exclude hidden entries, symlinks and empty files.

* Reversed prefix and suffix hashes can have the same XOR. The four-file swapped fixture forces two full reads with the SSD policy, and zero reported duplicates. The work model allows symmetric pairs and identical-end cancellation but assumes no accidental digest collisions.
* [Discovery rules](../Fclones/Rules/Duplicates.msf) select stages and filter groups. C# owns traversal, file identity, hashing, regrouping, parallel loops and reporting. The runner requests the port's callback trace self-check and independently predicts logical work. The Rust diagnostic probe reports prefix and suffix hash counts and full bytes. Workers are per loop or pool. Logical hash input sizes do not measure storage traffic, queueing or thread occupancy.

The finite checks exclude concurrent filesystem mutation, mixed devices, arbitrary filename encodings, other compression formats and full upstream option parity. The six deliberately inconsistent streams, four corrupted group reports and three incorrect work reports are local controls. They are never counted as upstream application cases.

## Attribution

No upstream sources, binaries or private datasets are bundled here. The PARSEC reference uses [Dedup at 9484e00](https://github.com/cirosantilli/parsec-benchmark/tree/9484e00b731815533b0014c5db8615865cafa8c0/pkgs/kernels/dedup/src), [Princeton University BSD-3-Clause terms](https://github.com/cirosantilli/parsec-benchmark/blob/9484e00b731815533b0014c5db8615865cafa8c0/LICENSE) and the bundled SHA implementation's separate notices. The reference build records the Darwin mutex fallback for pthreads. The Rust reference uses [fclones v0.35.0 at a74f90d](https://github.com/pkolaczk/fclones/tree/a74f90d293e05856d19a4c0ac2b29b46ef16cf23/fclones/src) under [Piotr Kołaczkowski's MIT license](https://github.com/pkolaczk/fclones/blob/a74f90d293e05856d19a4c0ac2b29b46ef16cf23/LICENSE). Retain applicable dependency notices if redistributing reference artifacts.

## Comparing checked reports

After the [full runs](../README.md#reproduce-the-flagship-comparisons), assign `FILES_REFERENCE` to the path printed by the full Rust driver. Use one complete run, including all three generated sizes.

```sh
python3 Benchmarks/AppChecks/parity.py tmp/dedup-reference/evidence.json tmp/port-dedup.json "$FILES_REFERENCE" tmp/port-files.json
```

This checks the full matrix, including the six PARSEC inputs, both segmentation policies, per-case decision and archive digests, and stage counts under the device policy observed by the Rust probe. It reports SHA-256s of the four reports. It trusts their original collectors. Run the independent controls too.

`python3 Benchmarks/AppChecks/alternating.py --scale medium --repeat 10` runs only B. It verifies the pinned local binaries and measures five fresh-process variants on a single generated tree after a full byte scan. The first block warms the caches. Subsequent blocks rotate the order and alternate direction. All reports are checked outside timing. Peak RSS is in bytes. CPU time is user plus system. Width two applies to each upstream pool or to the .NET parallel loop. Report sizes and hash providers differ. The `host-groups` control removes the generated policy from the same C# app. The reference's default hash is a separate application configuration.
