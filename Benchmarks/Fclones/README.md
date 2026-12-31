# Read-only duplicate discovery

Run the self-contained correctness suite from the repository root with .NET 10 and Python 3. It builds the generated library and C# app without downloading packages. Use macOS or Linux with libc statx. The development runs used Apple Silicon.

```sh
python3 Benchmarks/Fclones/check.py
```

For a shared generated workload, use the sibling [reference fixtures](../FclonesReference/fixtures.py). Choose a fresh input directory. All builds, generated data and evidence stay under the repository's ignored tmp directory.

```sh
sh Benchmarks/Fclones/run.sh build
python3 Benchmarks/FclonesReference/fixtures.py mixed tmp/fclones-input
dotnet tmp/fclones/app/Fclones.dll tmp/fclones-input 2 ssd groups cil
python3 Benchmarks/Fclones/measure.py --profile ssd other > tmp/fclones-evidence.json
```

The last command generates fresh trees. Use `--scale mixed` for a shorter run or `--fixtures PATH` for a local copy of the shared generator. The build and test suite work independently of that generator. In a checkout whose root SDK project includes every C# file, exclude `Benchmarks/**/*.cs` from its Compile items. The app builds via the existing [MonadSharp targets](../../Experiments/BuildIntegration/MonadSharp.targets).

## Interface and scope

```text
sh Benchmarks/Fclones/run.sh DIR [1|2] [ssd|other] [groups|files] [cil|host] [kernelSamples]
```

Defaults are one worker, SSD, groups, CIL, single discovery. The wrapper builds first. For measurements invoke the prebuilt DLL directly. Standard output is a compact JSON array of duplicate groups, each an ordinal-sorted array of relative paths, sorted again by first path. It has no trailing newline. The app writes one JSON metrics object to standard error. The wrapper also writes build logs there.

This is a benchmark competitor for a stable generated tree. It implements the duplicate grouping subset of [fclones 0.35.0](https://github.com/pkolaczk/fclones/tree/a74f90d293e05856d19a4c0ac2b29b46ef16cf23), with SHA-256, minimum one byte, no ignore patterns, hidden entries excluded, 4096-byte prefix and suffix settings, and no cache. See [group.rs](https://github.com/pkolaczk/fclones/blob/a74f90d293e05856d19a4c0ac2b29b46ef16cf23/fclones/src/group.rs) and [device.rs](https://github.com/pkolaczk/fclones/blob/a74f90d293e05856d19a4c0ac2b29b46ef16cf23/fclones/src/device.rs). Credit to Piotr Kołaczkowski and contributors. The [upstream MIT notice](LICENSE.fclones) is included. All measured trees are locally generated synthetic data.

1. Walk regular, nonempty files. Skip dot names, symlinks and special files. Collapse device and inode aliases for work and eligibility. Return all names only when at least two physical copies qualify.
2. For each eligible length, hash the first min(length, 4096) bytes. Drop singleton hashes after each stage.
3. For surviving files of at least 64 KiB on `ssd` or 64 MiB on `other`, hash the final 4096 bytes. Regroup by the XOR of prefix and suffix SHA-256 across the entire length bucket.
4. Hash every remaining file of length **at least** 4096 in full, including those exactly 4096 bytes long. Smaller files already have a complete hash.

Like the pinned hash-based mode, equal length and final digest determine equality. There is no extra byte comparison in the timed implementation. The independent test oracle uses actual bytes. There are no cleanup commands, cache, physical disk ordering, transforms, device discovery, per-device pools, multi-root rules, or full upstream reporting. Choose the profile that matches the reference probe. Treat errors as fatal. Use only stable, trusted trees with UTF-8 names. Metadata and opens are separate, with no protection against paths changing between them. The app performs no file writes. Reading can affect filesystem access times.

## Division of work

[Catalog.cs](Catalog.cs) walks the tree and identifies physical files. [Program.cs](Program.cs) groups them by length, orders the partitions by descending population then length, selects the schedule, and sorts the final report. Both engines use the same stable inventory and SHA-256 implementation.

In the `cil` engine, [Duplicates.msf](Rules/Duplicates.msf) compiles to DuplicateRules.dll. The generated Discover export decides whether and how much to read at each stage. It orders Prefix, Suffix and Contents on a private provider for each size partition. Only scalar counts and window sizes cross that generated interface. Sizes saturate at Int32.MaxValue for threshold comparisons only. The host retains 64-bit I/O lengths.

[Bucket.cs](Bucket.cs) declares three [MapPlan](../../Experiments/Computation/MapPlan.cs) contracts in C#. [MapRunner](../../Experiments/MapExecution/MapRunner.cs) verifies the supplied binding and applies it once per input, returning results in input order.

| Operation | Effect | Input and result | Work |
|---|---|---|---|
| `Fclones.DiscoverBucket` | Read | SizePartition → Bucket | In `groups`, evaluate one independent size partition. Each item gets a fresh provider, digest state and survivor list. |
| `Fclones.Digest` | Read | Candidate → bytes | For each admitted stage, C# reads the requested range, computes SHA-256 and combines any suffix with its previous prefix. |
| `Fclones.Rules.Keep` | Pure | int → int | Apply the generated Keep export to each digest partition's physical file count. The returned flags select survivors. |

The first two labels describe host operations. The model controls iteration, binding checks and result order. The host supplies the file handles, positional reads, 64 KiB thread-local buffers, digest grouping and storage. Callbacks finish synchronously. Each read returns fresh digest bytes. The provider updates its candidates only after that stage's entire read map succeeds. The read effect relies on a stable tree and exclusive provider ownership. Ordered state never passes between map items.

The `host` control uses direct C# stage decisions and count checks. It calls [CollectionExecution.Map](../../Experiments/Runtime/CollectionExecution.cs) directly at the requested scheduling level, bypassing all three plans. The generated rules, map dispatch and extra temporary arrays therefore all contribute to any timing difference.

### Scheduling and counters

A single [CpuExecution.Limit](../../Experiments/Runtime/CpuExecution.cs) scope bounds the discovery calls. Two workers allow the caller and at most one helper. A fault drains admitted work and prevents a partial report.

- `groups` runs the bucket map with the requested width. Its inner digest and Keep plans run inline at width one. A single large bucket offers no sibling work.
- `files` visits the size partitions serially. The digest and Keep maps run consecutively at the requested width. Each stage waits for all digests before forming new partitions, including XOR collisions across prefixes.
- `mapCalls` and `mapItems` retain the original counts for the chosen scheduling level. In `groups` this means one bucket map, even for an empty tree. In `files` these count admitted digest maps and physical file reads.
- `bucketPlanCalls`, `digestPlanCalls` and `keepPlanCalls` count completed model maps, including inline maps. `planItems` sums their result lengths. The host control reports zero for all four. These counters overlap the scheduling counters and do not measure thread occupancy.
- `stages` counts admitted callbacks or direct host equivalents. `skippedStages` counts remaining opportunities out of three per bucket. `cilKeepCalls` counts explicit Keep decisions after regrouping and excludes inline decisions inside Discover. Byte totals count logical hash inputs.

## Verification and measurement

The check runs both engines, both suffix thresholds and both scheduling levels at widths one and two. With `FCLONES_VERIFY_TRACE=1`, it serializes and reloads the map contracts before binding them. The suite checks model and scheduling counters independently. It verifies empty maps, all-skipped stages and 32 pairs with 32 decoys in one size bucket. It repeats each discovery, checks exact groups and work counts, compares metadata and content before and after, and enables runtime callback tracing to verify order and completion. Cases cover singleton sizes, hard links, symlink loops, a FIFO, escaped names, all window boundaries, differing heads, middles and tails, and swapped prefix/suffix pairs with equal XOR. Sparse files exercise the 64 MiB threshold and sizes beyond signed 32-bit range without reading the body. The script also checks error exits.

[measure.py](measure.py) runs three shared scales and rotates five variants across five rounds. Each variant gets a warmup process with five additional in-process samples. The script checks exact stdout SHA-256 against a whole-byte oracle and pinned digests, validates work, then verifies the input manifest again. Filesystem caches are warm. Compare results under the same load and profile.

- **A** measures the first discovery from scan through sorted groups, including first-use costs inside that interval. This follows the reference group_files boundary, with different report ordering and runtime startup costs.
- **B** measures the same fresh process externally from launch through exit, including dotnet startup, JSON output, metrics and temporary file capture. Upstream emits a richer JSON report. No compiler build or fixture generation is timed.
- **Warm discovery** uses a separate process, discards the first discovery and verifies identical output between iterations. Use it to study the managed implementation after startup.

The raw report contains timings in milliseconds, per-phase times, process CPU and peak RSS, settings, counters, source and assembly hashes, and fixture and result checksums. These are exploratory results under contention. A fast host hash or scheduling change does not establish a generated-code speedup.

For cross-language comparisons use the reference SHA-256 lanes and the observed device threshold. Even with identical digest semantics, provider costs can differ. The .NET host uses System.Security.Cryptography. The reference uses Rust sha2 with its own backend selection. The default upstream Metro lane measures a different hash. This competitor does not implement Metro.
