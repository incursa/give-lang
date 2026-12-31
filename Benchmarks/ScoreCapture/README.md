# Fresh-process scorecard

This macOS arm64 harness puts the [direct Queens traversal](../Queens/), [PARSEC dedup](../DedupReference/), [frame scan](../Discovery/) and [dense record pipeline](../Jq/) in one report. Each row describes one deployed configuration. Compare the same input, requested width, cut policy and clock. There is no aggregate score.

## Reproduce

Use a clean source archive carrying its full revision in the tar PAX comment. Extract it, overlay this directory if needed, and run from that root. Requirements include Python 3.10+, the .NET 10 SDK, Apple Clang and linker, libomp with OMPT, FFmpeg and jq. The reference capture used SDK 10.0.302, Clang 21, FFmpeg 8.0 and jq 1.7.1-apple. Set LIBOMP_PREFIX if Homebrew cannot locate libomp.

Pass a trusted populated lab cache directory. The harness copies the pinned BOTS tarball from bots/, the native bin/, inputs/, LICENSE and both build manifests from dedup-reference/, and the extracted NuGet caches dedup-aot-cache/ and native-aot-packages/. The second cache includes the application host pack. [packages.json](packages.json) pins the .NET 10.0.16 package archives. Use a locally prepared cache matching the measured platform. Existing upstream build scripts are reused unmodified. The Dedup AOT builder configures a public feed, so provide its complete cached packages before running in an offline environment.

```sh
python3 -B Benchmarks/ScoreCapture/capture.py "$ARCHIVE" --cache "$LAB_TMP"
python3 -B Benchmarks/ScoreCapture/capture.py "$ARCHIVE" --verify
python3 -B Benchmarks/ScoreCapture/test_capture.py -v
```

Use a fresh scratch root per capture and run one timing driver at a time. The first command stages files, builds and runs all three drivers sequentially. The second rehashes source, executable and fixture pins, regenerates independent expectations, checks every trial and replays the PARSEC audit with rejection controls. It compares the resulting scorecard with the saved one. Use `--summarize` to regenerate just the scorecard from an intact capture. Keep the same absolute root for verification because raw process arguments and native-tool paths are checked. The evidence-dependent tests skip when raw files are absent.

## Data contract

[scorecard.json](../../tmp/scorecard.json) has schema `give.score.v1`. Its top level records the archive revision and SHA-256, harness and evidence hashes, host, SDK, runtime, upstream pins, and rows. Every row has family, case, engine, workers, input_sha256, work and process_ms. Queens and PARSEC also have roi_ms. Each clock has n, median, min, max, cv, variable and samples in block order. Time units are milliseconds. CV uses sample standard deviation divided by arithmetic mean. The variability flag means CV above 10% or range above 25% of the median. This descriptive rule calls attention to dispersion and carries no statistical significance claim.

Each engine starts a fresh process once per block. A seeded shuffle changes launch order. Every launch is verified, including one discard followed by nine measured blocks. The discard can prime filesystem caches. First-use JIT costs remain in later processes. No affinity, thermal isolation, cold storage or identical native and managed utilization is assumed. The original drivers retain their tiering controls. Tiering is disabled for Queens and the two single-worker pipelines. PARSEC keeps its existing runtime defaults.

| Raw evidence | Checks and scope |
|---|---|
| [Queens](../../tmp/score/queens.json) and [build commands](../../tmp/score/build.json) | Pinned BOTS C serial and manual-cutoff OpenMP, generated JIT and Native AOT. Full-search clock spans empty board through reduction. The outer clock includes launch, reporting and exit. |
| [PARSEC](../../tmp/survey/matched.out) and [independent audit](../../tmp/survey/matchedaudit.out) | Native, generated window and cooperative schedules in JIT and Native AOT, plus a cooperative C# control. Preloaded input through archive close. Every output must byte-match the uninstrumented reference, decode correctly and have identical decisions within a case and cuts. |
| [Frames and records](../../tmp/pipelines.json) | Whole processes only. Raw stdout, commands, clocks, tool and generated-assembly hashes, runtime probes, shuffled order, work and summaries. |

### Interpreting the comparisons

- **Queens.** The host invokes the generated PrefixSearch entry once. The JIT publish and the Native AOT compiler receive byte-identical generated traversal, rules and runtime library inputs. The host checks dynamic-code support, runtime and processor count. Python independently computes valid boards, placements, rejected candidates, pair tests and frontier size. BOTS verifies solutions in every timed process. Separate OMPT diagnostics check the numeric result, actual team, task creation, completion and waits. Native pair counts are inferred from the algorithm. Managed search includes counters, and the managed frontier contains accepted prefixes only. BOTS creates tasks before testing candidates. The serial control has no cutoff. Queens input hashes refer to the UTF-8 descriptor `empty:NxN` with both N values replaced by the board size.
- **PARSEC.** Compare serial only to serial and pthreads only to pthreads. The native -t 2 configuration uses eight pipeline threads plus a coordinating main thread. The managed limit of eight includes the caller. The native pipeline sets up queues before the timer. Managed scheduler setup, counters and first-use JIT within the driver count. The generated driver uses host chunking, SHA-1, index, zlib and file services.
- **Frames.** FFmpeg blackframe and the emitted segment pipeline consume identical 64-frame 160×90 gray8 input. All ordered frame index and percentage pairs must match the histogram oracle. FFmpeg demux and metadata work differs from managed streaming and text reporting. FFmpeg has one codec and filter thread requested at each relevant boundary. This does not cap every OS thread.
- **Records.** jq and each emitted record pipeline produce the same scalar integer sum on canonical decimal JSON lines. Full and Take(10) read the same dense fixture. Compare within each mode. Give reads the whole file into memory before processing. Logical demand comes from the Python oracle and cannot establish physical reads or decoder calls. jq parses JSON while the compiled pipeline uses the integer decoder.
- **Deployment.** SearchHost and Pipeline use self-contained JIT and Native AOT builds against .NET 10.0.16. The managed hosts use the same source within a case. The generated libraries match byte-for-byte before AOT compilation. Published host binaries can differ. PARSEC uses the existing runtime-matched driver. These are exploratory comparisons between complete deployments.
