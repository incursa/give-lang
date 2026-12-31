# Checked process benchmarks

Run from the repository root on macOS or Linux with Python 3.10+ and its standard library. Build the target separately. Use only trusted commands and generated or licensed public inputs. This runner executes each command directly with the caller's environment and working directory, closed stdin and captured stdout/stderr. It runs one child at a time.

```sh
sh Benchmarks/Harness/example.sh
python3 -B Benchmarks/Harness/test_run.py -v
```

The example generates an 8 MiB sequence of bytes 0 through 255 repeated 32,768 times under `tmp/harness-example/`. It writes two independent controls.

| Track | Report | Work under test |
| --- | --- | --- |
| A · matched kernels | `baseline.json` | Read the pattern, compute CRC32 with Python's zlib binding and print the result. A peer must match both input and work. |
| B · complete applications | `application.json` | Launch Python's gzip CLI and decompress a generated file. Verify the recreated bytes after exit. |

These are synthetic smoke tests. Both are host-only, with no MonadSharp source, plan, automatic scheduling or explicit concurrency. The runner and tests are original project code. The examples use installed CPython (PSF License) and zlib (zlib license). No external code or datasets are vendored.

## Wrap a worker

```sh
python3 Benchmarks/Harness/run.py --name sum --variant python --track A \
  --source generated-demo-v1 --input range-1000000 --version-cmd 'python3 --version' \
  --expect-json '{"count":1000000,"sum":499999500000}' --units 1000000 --unit integers \
  --warmup 1 --repeat 7 --out tmp/sum.json -- python3 -c \
  'import json; a=range(1000000); print(json.dumps(dict(count=len(a),sum=sum(a))))'
```

Use one variant, worker count and input per report. Track A requires equivalent algorithm, kernels, semantics and work. Track B permits different implementation strategies against the same application contract. Keep process results separate from internal kernel timers, builds, traces and correctness-only suites.

* Set `--source` to the tested checkout revision, or the archive ID plus a local variant label. Include modified sources, DLLs, scripts and generated code with repeated `--artifact PATH`. The runner hashes the command executable automatically. Repeat `--input-file PATH` for each immutable input or a verified dataset manifest. Input and artifact digests are checked again after the series.
* Supply `--meta FILE.json` for a JSON object with input origin, upstream revision/license, build flags, JIT and cache policy, concurrency settings, work definition and limitations. Identify which work belongs to source, plan, optimizer, scheduler, BCL, host code and manually managed threads. Include source size and concurrency code counts where available. Repeat `--version-cmd 'dotnet --version'` for relevant tools. Use portable paths. Arguments, expected results, metadata and version output are published verbatim in the report.
* `--workers N` sets `DOTNET_PROCESSOR_COUNT`, `OMP_NUM_THREADS` and `RAYON_NUM_THREADS`. Pass the application's own limit as well. These settings provide hints, with no affinity or OS quota enforcement. Check actual concurrency independently. Run 1, 2 and higher counts separately.
* Require exit code zero and one oracle. `--expect-text TEXT` compares trimmed UTF-8 stdout. `--expect-sha256 HEX` checks exact stdout bytes, including line endings. Add `--expect-file PATH` to hash a generated regular file instead. Its identity, size or nanosecond modification time must change on every launch. Use a dedicated output path. Timestamp checks detect accidental stale output, but a touch alone can defeat them.
* `--expect-json OBJECT` compares a nonempty subset of top-level keys, including full nested values and numeric types. Emit a single JSON object. Check an independently derived result **and** actual work counts. Missing keys, duplicates and nonfinite numbers fail. `--metrics-key metrics` additionally records a nonempty flat JSON object of nonnegative numeric counters as `samples[].counters`. Name units explicitly, e.g. `allocated_bytes`, `gc_count`, `copied_bytes`, `read_bytes`, `written_bytes`, `tasks_started`, `tasks_completed`, `skipped`, `canceled`, `scheduler_ns`, `wait_ns`, `critical_path_ns`. Omit unavailable observations. Self-reported counters require independent validation.
* `--units N --unit NAME` computes throughput from declared useful work per process. Count the work that actually finished. An output digest alone cannot establish equivalent work.

## Measurement and regression checks

Each launch includes process creation, runtime startup, JIT, execution, output and exit. `perf_counter_ns` stops on return from `wait4`. Hashing and correctness checks occur outside this interval. Default warmup is one checked launch, followed by five measured launches. A fresh process loses in-process JIT state. Input hashing and warmup can prime OS caches. Hold machine load, power, build flags, data, cache state and runtime configuration constant. Alternate variant order across independent series. Treat contended measurements as exploratory.

`monadsharp.benchmark.v1` stores the replay arguments, source, artifact hashes, protocol, environment and raw samples including phase, exit status, wall nanoseconds and seconds, user/system/total CPU seconds, faults, context switches, peak RSS bytes when available and output sizes/digests. Resource values come from per-child OS accounting, including any descendants charged by the OS. Linux RSS is converted from KiB and macOS reports bytes. Avoid detached processes and build wrappers. RSS is a high-water mark, unsuitable for summing concurrent processes. CPU divided by wall alone cannot prove the target kernel ran in parallel.

Summaries exclude warmup and give minimum, median, mean, nearest-rank p95, maximum and sample standard deviation (null for one observation). With fewer than 20 samples p95 is the maximum. Use more samples and repeat noisy comparisons before acting.

To compare revisions, rerun the sum command above with a new `--source`, replace `--out tmp/sum.json` with `--out tmp/current.json --baseline tmp/sum.json --max-regression-pct 10`, and keep the protocol fixed. The gate requires identical track, variant, command, inputs, artifact paths, harness, metadata, expectations, environment and sample settings. Executable and artifact contents may change across revisions. A median wall increase strictly over the threshold (default 10%) flags a regression. This is a screening rule without statistical significance guarantees.

The top-level `sha256` covers compact key-sorted Python JSON with the digest field removed. The runner checks this digest and recomputes baseline statistics. Protect against a rewritten report and recomputed digest with `--baseline-sha256 HEX`, the SHA-256 of the entire baseline file pinned separately when collected. The built-in digest alone provides no authentication.

Exit 0 means success. Exit 1 writes a failed trial without aggregate statistics, or a regression report with measured statistics. `--timeout` defaults to 300 seconds per child and terminates the process group on expiry. Exit 2 indicates a setup, incompatible baseline or usage error. In that case an older output can still exist. Only consume evidence from a run whose status you checked. The tests exercise incorrect and stale outputs, malformed JSON, timeout, changed inputs, warmup and measured failures, a real slowdown, cross-track and worker mismatches, and both plain and rehashed baseline tampering.
