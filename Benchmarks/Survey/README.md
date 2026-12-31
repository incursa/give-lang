# Private performance survey

For a checked per-revision baseline and raw metric extraction use [the series workflow](Series.md). For snapshots, offline reports and revision comparisons use [performance history](../History/). The steps below describe the original broad survey.

This is a local harness for the 970309f archive on Apple Silicon macOS. [Inventory](inventory.txt) maps every original benchmark directory, the top-level comparison and each Experiments/*Bench project to [commands](cases.txt). Correctness checks and diagnostics appear alongside timing drivers. There is no aggregate score. Task Bench results must stay internal.

## Reproduce in a fresh archive

Use the same trusted cache and machine as the original run. Requirements include SDK 10.0.302, Python 3.10+, Node, jq, FFmpeg, Apple Clang, libomp, zlib and the cached Rust 1.90 toolchain. The stage script copies the specified lab assets into this archive, including the Rust registry, manifests and binaries. Public downloads for the pinned UTS archive, fclones archive and .NET runtime packs may still be needed. No publication or version-control commands are part of this workflow.

Run from the archive root. In the original lab layout the source cache is two levels up under tmp.

```sh
mkdir -p tmp/survey
python3 -B Benchmarks/Survey/stage.py ../../tmp > tmp/survey/staging.txt
python3 -B Benchmarks/Survey/run.py
python3 -B Benchmarks/Survey/verify.py
```

The runner uses an advisory file lock shared by survey runs in the archive. Avoid independent timing drivers on the same host. `--list` prints the ordered commands. `--resume` skips previously successful commands with the same arguments and an existing stdout file. It assumes the same archive and intact generated files. Named commands run in manifest order and need their prerequisites. To retry the matched deployment comparison after its builds, use `python3 -B Benchmarks/Survey/run.py matched matchedaudit roiview`. Some upstream commands require a new output path. A new survey belongs in a fresh archive.

## What is measured

The wrapper sets two logical processors for .NET by default. Workload-specific settings take precedence. The primary preloaded encoder comparison explicitly removes the override. The version-matched launcher uses the restored .NET 10.0.16 runtime privately under tmp. It verifies the runtime from the encoder before timing. Every child gets a separate stdout and stderr file under tmp/survey. All launch records append to runs.jsonl. Per-command elapsed time includes setup and verification. Use the workload reports for performance.

The top-level pair comparison reuses compare.measure with an explicit archive identity and cached or rebuilt Rust control. For Task Bench the staged upstream OpenMP binary and native bridge are checked against cache metadata and used with a freshly built managed host. The separate native profiling driver uses the cached instrumentation builds after hash checks. Neither control rebuilds the pinned external source. The survey exercises the existing algorithms unchanged. It also times the current LogScan and incident demo with independent expected outputs. verify.py checks driver completion, family coverage, archive parity, common pair vectors, warm sample medians and ROI audits. It writes tmp/survey/verified.json. The human report for this machine is in tmp/results.md.
