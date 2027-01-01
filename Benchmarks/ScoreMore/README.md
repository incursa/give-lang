# Round 35 process comparisons

Six cases compare a native reference with self-contained JIT and Native AOT programs. All managed programs use .NET 10.0.16, one reported processor, tiering disabled and the same source within each case. The host checks the runtime version, processor count and dynamic code support at launch. The harness checks the compiler API hashes and requires byte-identical generated input assemblies for JIT and AOT. All measurements are exploratory and private.

## Reproduce

Start with a clean macOS arm64 archive at `8e79f30821d87d2a5a21a5753bf69c027c257e27`, then overlay Benchmarks/ScoreMore. Use Python 3.10+, Apple Clang, clang++ and the .NET 10 SDK. The original run used SDK 10.0.302 and Apple Clang 21. Supply an existing trusted lab cache like the staged Round 33 tmp directory. It needs uts-benchmark-code.zip, fclones-reference/build.json, fclones-reference/target/release/fclones and native-aot-packages containing the seven [pinned packages](../ScoreCapture/packages.json). The harness copies these items into the isolated archive. Use a fresh location for a new capture.

From the extracted root, set ARCHIVE to the original tar with its PAX revision comment, CACHE to the lab cache and LOCK to the advisory lock shared by timing jobs.

```sh
python3 -B Benchmarks/ScoreMore/capture.py "$ARCHIVE" --cache "$CACHE" --lock "$LOCK"
python3 -B Benchmarks/ScoreMore/capture.py "$ARCHIVE" --verify
python3 -B Benchmarks/ScoreMore/tests/test_capture.py -v
```

Each case takes an exclusive fcntl lock during the shuffle of fresh processes. One checked discard per arm precedes nine measured blocks. Each block launches the reference, JIT and AOT exactly once in seeded order. A monotonic parent timer starts before subprocess creation and ends after both output streams are captured and the process exits. Verification follows that interval. This includes startup, any first-use JIT, input access and reporting. Expect warm filesystem caches. The process is unpinned and other shared-host work can affect results.

[more.json](../../tmp/more.json) contains the renderer rows. All sample arrays use milliseconds. [verified.json](../../tmp/more/verified.json) contains raw file digests, tool and source identities, input assembly hashes, medians, ranges and sample CV. The variability flag means CV above 10% or range above 25% of the median. It is descriptive. The raw files under tmp/more retain each command, output, block, process timer, host load and executable digest. The verification command checks all artifacts in their original paths without launching timed binaries. The initial audit option can create the manifest once when the stages have been run separately.

## Boundaries and correctness

- **UTS T1 and T3.** The [reference builder](../UTS/reference.py) checks the cached upstream archive, original tree flags and release revision. Input SHA-256 covers the exact UTF-8 argument string. Each launch must match published node, leaf and maximum-depth counts. Managed engines additionally check a 64-bit sum of node tags. Generated UtsRules controls branching. The host implements an explicit stack, draw calculation, SHA-1 and checksum. Upstream C uses recursive DFS and its bundled BRG SHA-1. These timings cannot isolate the branching rules.
- **fclones small, mixed and medium.** The stock Rust 0.35.0 CLI runs with SHA-256, one worker per named pool, 4 KiB prefix and suffix windows, and a one-byte minimum. Width one per Rust pool can involve multiple OS threads. The managed runtime receives a single-worker limit. Generated DuplicateRules controls stage admission and survivor decisions. Host code performs enumeration, hash operations, maps and grouping. Each run must match all duplicate paths independently grouped by file bytes. The CLI also checks file hashes, lengths, report totals and each logged pruning stage. A preliminary stock CLI run distinguishes the two supported suffix policies by their known redundant-path counts on these fixtures. Managed work counters must match the fixture model. Native hash counts and byte totals are inferred from the same model and pruning logs. They do not measure physical reads. Manifest SHA-256 covers relative names, byte lengths and content digests. The stock CLI emits more metadata than the managed report.
- **fclones deployment detail.** The optional diagnostic probe binary had a driver source hash different from this archive. It is excluded from staging and measurement. The ordinary fclones executable is independently pinned. Reflection-based optional trace serialization in Bucket.cs triggered Native AOT IL2026 and IL3050 errors. The [adapter](bucket.py) creates a scratch copy omitting only the disabled plan serialization round trip for both managed hosts. The verifier checks this exact edit. The original plans, bindings, hashing, pruning and scheduling remain in use. No AOT warnings are suppressed.
- **Dense.** The local [direct C++ control](../Native/direct.cpp) uses the original runner's cpp mode. Both managed hosts invoke generated NativeRules.Dense on each little-endian input pair. The deterministic seed is 152026. Each engine must process 65,536 rows and produce the same ordered digest as the independent Python arithmetic oracle. The input hash covers all 524,288 file bytes. This is a local synthetic control with a short process duration, so startup can dominate.

Do not pool case results. Compare engines only within a row.
