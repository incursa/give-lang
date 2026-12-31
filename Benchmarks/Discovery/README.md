# Choosing the next workload

[The register](candidates.json) covers nine open-source workloads. Each record links to the project license and behavior references and specifies generated inputs, two baselines, host responsibilities, worker controls, an oracle and limitations. This directory runs FFmpeg. The [jq study](../Jq/) covers the integer-stream subset of the jq proposal. No project code, scenes, media or reference datasets are bundled.

See [the matched captures](../Scorecard/) for the DuckDB and ripgrep subsets. [Ninja](../Ninja/) checks incremental behavior separately. The libvips, SciPy, QuantLib and pbrt studies remain proposals.

Run from the repository root. The register and negative tests use Python 3.9+ and the standard library. The reference additionally needs .NET 10 SDK and an installed FFmpeg CLI with rawvideo, gray8, blackframe and metadata support. Tested with FFmpeg 8.0. There is no automatic download.

```sh
python3 Benchmarks/Discovery/validate.py
python3 Benchmarks/Discovery/run.py
```

Each run builds into a fresh ignored `tmp/discovery-*/` directory with up to two build jobs. The printed `evidence.json` contains the source, binary and input digests, environment, raw A ticks and B nanoseconds, medians, checked frame records and suppression counts. Times are exploratory on a shared host.

## How to read the ranking

Scores are judgments about the current [library profile](../../Experiments/Library/README.md), independent of measured speed. Sum the four components, then prefer higher source coverage, higher scheduler score and finally alphabetical ID. Generated input avoids asset licensing ambiguity. Project license labels are upstream descriptions. Check the selected build and dependencies separately before redistribution.

| Component | 1 | 2 | 3 | 4 |
| --- | --- | --- | --- | --- |
| Source coverage | Small predicate | Orchestrated providers | Substantial row arithmetic | Full fixed-size kernel |
| Scheduler opportunity | Mostly sequential | Fan-out or guards | Shared dependencies or early termination with observable avoided work | |
| Access | Heavy build | Native library setup | Standalone CLI | |
| Oracle | Reproducibility work | Controlled configuration or tolerance | Exact generated expectation | |

FFmpeg, jq and Ninja each score 11/13. The [jq study](../Jq/) tests ordered demand. The [Ninja study](../Ninja/) tests shared dependencies and incremental skips. For Ninja, run the same compiler on both sides and track which commands actually start. A faster no-op build says little about concurrent execution. The lower-ranked scientific and rendering workloads would move up with native arrays, loops and floating point.

The offline validator checks shape, duplicate keys and IDs, category coverage, scoring, status, policy and HTTPS source fields. It does not fetch links, interpret licenses or prove provenance. The project and documentation links in each row record the sources reviewed.

## FFmpeg reference

The [blackframe manual](https://ffmpeg.org/ffmpeg-filters.html#blackframe) and [8.0 implementation](https://ffmpeg.org/doxygen/8.0/vf__blackframe_8c_source.html) specify the pixel comparison, percentage and metadata behavior. The installed FFmpeg executable is the only upstream program in this comparison. See [FFmpeg licensing](https://ffmpeg.org/legal.html) and the recorded output of `ffmpeg -L`. The local build reports GPL version 3 or later.

Python generates 64 raw 160 × 90 grayscale frames, including adjacent pixel values 31 and 32, and counts one pixel below, at and above the 98% cutoff. No upstream media or codec throughput is involved. The histogram oracle compares every emitted pair in order, including missing, extra and duplicate frames.

* **A · Matched scan.** [Give](BlackFrame.gv) counts eight samples and computes the truncated percentage and decision. Zero means suppressed. A positive code means percentage plus one, so an accepted 0% is representable. The [host](Host.cs.in) runs identical loops, block summation and delegate signatures with direct C# or emitted CIL. Each pass includes 115,200 block calls and 64 decisions. It excludes file reads, serialization, compilation and validation of the result vector. Two warmup pairs precede six alternating measured pairs. Tiering is disabled. The scalar call boundary and validation are potential costs. A does not time upstream FFmpeg.
* **B · Complete processes.** Six alternating pairs run the generated .NET scan CLI and the FFmpeg filter graph on the same file. Timing includes process launch, input, output capture and exit. Python parses and checks results afterward. FFmpeg emits frame metadata and uses a null video sink. The host reads the full file and prints compact pairs. Their output formats and buffering differ. Startup and framework overhead can swamp a short scan. There is no cold-cache guarantee.

Both use one application worker. Input, filter and output thread options are set to one for FFmpeg. Runtime support threads may still exist. Synchronous CIL creates no asynchronous scheduler tasks. All frames are scanned. The default 42 accepted frames and 22 suppressed metadata records measure conditional output only. No inference about fork speedup follows.

The `Count8` expression adds eight `Dark` calls directly. The helper calls expand to a pure 48-step integer graph. The C# host still selects eight pixels at a time, accumulates block totals and marks frame boundaries. The second implementation below moves these choices into a Give program.

## Segmented implementation

```sh
python3 -B Benchmarks/Discovery/segments.py
```

[Frames.gv](Frames.gv) specifies a frame width of 14,400 bytes, counts samples below 32, computes the truncated percentage with checked arithmetic and emits the original indexes and percentages at or above 98. [SegmentHost](SegmentHost/Program.cs) references the resulting SegmentPipeline.dll, Monad.Runtime.dll and the byte provider. It contains no pixel loop. The runtime reduces each borrowed slice synchronously. This example consumes raw grayscale bytes. A codec or video container is outside the comparison.

The command compares the interpreter, JS, Wasm stages and emitted CIL against the histogram oracle on all 64 frames. The warm scan measures six checked samples after two warmups per path, in separate batches. The scalar hosts reuse a code array. The segmented run creates indexed pairs and includes a byte predicate call per sample. It also records current-thread allocations. The process comparison rotates and reverses the three launch orders across six rounds. FFmpeg, the scalar host and the segmented host produce different output formats. Use these diagnostics to locate work, without inferring kernel rankings from process times.

Use `--offline` for the CI subset without FFmpeg or fresh process comparisons. The driver stores generated data, plans, assembly hashes, samples and pairs in a fresh `tmp/segments-*` directory.

## Second pass

```sh
python3 -B Benchmarks/Discovery/test_discovery.py
python3 Benchmarks/Discovery/run.py --check
```

The first command mutates register fields and malformed metadata in memory and verifies rejection. The second checks all 256 patterns around the pixel threshold and all 14,401 dark counts against 101 percentage limits. It also checks five more threshold/amount pairs through both A and B. Expected record counts are 64 for 0/0, 0 for 0/1, 64 for 32/0, 39 for 32/100 and 63 for 255/100. These additional runs test correctness only.

If the shared harness is available, append `--harness Benchmarks/Harness/run.py` to the second command. It replays both B commands with one worker, checking each raw stdout digest against the semantically verified initial runs. Separate `track-B-ms_host.json` and `track-B-ffmpeg.json` reports appear beside the primary evidence. Keep the two formats and timing scopes distinct.
