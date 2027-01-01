# Survey series contract

`tmp/series.json` is a single UTF-8 JSON object. The default metrics are lower-is-better. History should match only identical metric IDs across different revisions, with the same host_sha256, input_sha256, work_sha256, boundary, unit and worker count. A different source_sha256 is expected. Do not use descriptive rows for gates. A variable row merits another run before interpreting a change.

* Top level fields are `schema` ("give.survey.v1"), `revision` (string), `source_sha256` (archive), `host` (object), `host_sha256` (canonical JSON digest), `metrics` (array) and `evidence_sha256` (path → digest).
* Every metric has `id` (stable slash-separated string), `family`, `case`, `variant`, `boundary`, `unit` ("ms" or "bytes"), `workers` (integer), `input_sha256`, `work` (object), `work_sha256`, `samples` (array of measured numbers in acquisition order, no warmups), `n`, `median`, `min`, `max`, `comparable` (boolean), `reason` (string), `variable` (boolean), `evidence` (relative file), `label` ("comparable" or "descriptive") and `cv` (sample standard deviation / mean).
* Comparable means like-for-like longitudinal eligibility only. A worker count is the configured budget, not observed concurrency. Zero denotes unknown or inapplicable. Each work digest includes the declared work, protocol and outcome, excluding timings, changing binary hashes, measured participation and peak concurrency.
* The canonical digest is SHA-256 of UTF-8 JSON with sorted keys, compact separators and ASCII escapes. Input digests refer to actual bytes when available and to canonical generated fixture definitions otherwise. Variability means CV above 10% or range above 25% of the median.

## Run against another archived revision

Use a clean extraction of the trusted source tar with the same Survey directory overlaid for both revisions. Use the cache and Apple Silicon toolchain described in [the survey guide](README.md). The input must be a plain source tar with the full commit in its global PAX comment. Example from the archive root, with a pre-existing lab cache at the relative path below.

```sh
python3 -B Benchmarks/Survey/stage.py ../../tmp
sh Benchmarks/Survey/baseline.sh 23d51f5 ../round33/base.tar
```

The wrapper checks the revision and every archived file outside Survey, fingerprints Survey scripts separately, guards resume against a different machine, revision or driver, and runs one timing driver at a time. Each successful command is reused when resuming the same capture. The command list is [series-cases.txt](series-cases.txt). The original survey remains available through run.py without --series-revision. Only the series protocol requests nine matched PARSEC samples plus one excluded block.

Recheck a completed baseline without launching benchmarks.

```sh
python3 -B Benchmarks/Survey/test_series.py
python3 -B Benchmarks/Survey/series.py --revision 23d51f5 --archive ../round33/base.tar --verify
```

Keep the source tar, complete tmp tree and driver overlay together. Evidence paths are relative to the archive root. The machine and driver fingerprints must still match for exact verification. A different checkout path can change native driver output paths. Copying a series JSON alone supports history comparison but loses independent raw-data replay.

For an early capture select completed groups, for example add `--groups parsec queens` and `--out tmp/early.json`. Only a complete extraction requires successful execution of the whole command list. The original 23d51f5 capture was assembled in sequential batches during development. The final command manifest and source files were verified against the recorded logs and tar after the runs. The preflight resume identity file applies to subsequent wrapper runs.

## Boundaries

Each process clock includes launch through exit. The PARSEC ROI is a fresh encoder call with preloaded input through output close, including any first-use compilation in the region. The process CPU clock sums CPU consumed over participating threads during that region. Native serial and one-lane managed runs use a budget of one. Native pthreads -t 2 creates eight pipeline threads including input and reorder. Managed cooperative execution budgets one caller and seven helpers. Observed peak kernels count concurrent kernel entries. They do not measure total OS threads. Matching archive bytes and stage work does not make the queue topology or provider implementation identical.

The comparison key distinguishes cold search, warm in-process search, process, CPU and allocation samples. Do not compare numeric values across distinct boundaries or inputs. jq and FFmpeg process measurements are descriptive. The matched stable-byte and scan controls supply separate in-process observations. Raw AsyncBench, ClrBench and CompilerBench text reports contain summary statistics only. The extractor retains their hashes but never synthesizes samples from those summaries. Task Bench remains private.
