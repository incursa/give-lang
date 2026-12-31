# Ninja incremental builds

The generated graph has three source files and four actions. Each file contains one ASCII decimal integer followed by LF. Each action writes canonical decimal with LF only when its result changes. All four rules use Ninja restat.

| Action | Inputs | Operation |
| --- | --- | --- |
| common | seed.in | Normalize the decimal spelling |
| left | common, left.in | Add |
| right | common, right.in | Multiply |
| total | left, right | Add |

The target is total. Left and right are unordered siblings. The initial inputs are seed 5, left 2 and right 3. Each scenario starts a new Ninja process in the same build tree. The table lists actions that actually start, including an injected failure. All other actions must stay idle.

| Scenario | Edit before launch | Expected starts | Total on disk |
| --- | --- | --- | ---: |
| clean | Initial files | common, left, right, total | 22 |
| noop | None | None | 22 |
| left-change | left.in becomes 4 | left, total | 24 |
| shared-change | seed.in becomes 7 | common, left, right, total | 32 |
| restat | seed.in becomes 007 | common, unchanged | 32 |
| restat-noop | None | None | 32 |
| failure | right.in becomes 4, fail right before publication | right, failed | 32 (stale) |
| retry | Clear the failure flag without touching any input | right, total | 39 |
| final-noop | None | None | 39 |

## Reproduce

Use Python 3.10+ and Ninja on macOS or Linux with a local filesystem. If Ninja is missing, install the pinned wheel **only** under the checkout’s ignored tmp directory. The scripts accept a path in the NINJA environment variable, then look in tmp/ninja-tool/bin and finally on PATH. The benchmark also accepts `--ninja PATH`.

```sh
mkdir -p tmp
TMPDIR="$PWD/tmp" python3 -m pip --isolated install --no-cache-dir --disable-pip-version-check \
  --only-binary=:all: --no-deps --target tmp/ninja-tool ninja==1.13.0
```

Run from the checkout root.

```sh
python3 -B Benchmarks/Ninja/run.py
python3 -B Benchmarks/Ninja/test_ninja.py -v
```

The default run alternates the order of job limits 1 and 2 over four fresh histories each. Use `--repeat 6` for six per limit. Each run prints a unique `tmp/ninja-*/evidence.json` path with raw events, exact output bytes encoded as text, successful targets from the Ninja log, skipped and blocked actions, per-launch wall and child CPU times, medians and source and executable digests. The directories beside it retain the graphs, traces, files and logs. Source edits wait for an observed newer filesystem timestamp before launch. Timing thresholds never decide correctness.

## What the checks establish

[build.ninja](build.ninja) is the generated workload’s fixed graph. The installed executable handles invalidation, dependencies, job admission, restat, persistence and retry. [action.py](action.py) owns parsing, arithmetic, failure injection and publication by same-directory replacement. The Python driver generates the inputs, controls one process at a time, sets the job limit and checks the evidence. The interpreter path, trace destination and one-shot failure flag are environment values outside Ninja’s command hash. The right input edit makes the failing edge dirty. The subsequent retry needs no new input edit.

[The independent oracle](oracle.py) specifies every expected outcome directly. It checks exact output bytes for **all four** targets, unchanged inode and mtime for outputs that should stay untouched, and a start and terminal event for every attempted action. A single append records each event. The checker allows either sibling order, checks prerequisites, bounds open action intervals and rejects duplicate work. Overlap of these intervals only describes the instrumented parts of commands. The driver cross-checks successful actions with newly appended targets in the tab-separated Ninja log. This small fixed history assumes no log compaction. Failure has no successful log entry, so the attempted action must appear in the trace.

Each nine-launch history has 14 starts, 12 changed publications, one unchanged action and one failed attempt. Of 36 possible target visits, 21 are skipped and one join is blocked by failure. Restat prunes downstream work after an unchanged output. A stale total after failure is deliberately retained and cannot count as a successful result.

[Adversarial checks](test_ninja.py) feed the oracle incomplete, duplicate, out-of-order, over-budget and incorrect event histories. Two real Ninja controls remove restat from an isolated graph to expose redundant work, then separately corrupt a current output while restoring its mtime. Ninja’s no-work decision alone cannot certify its bytes.

## Interpretation and limits

This is a track B whole-process experiment on a deterministic synthetic graph. Every launch includes Ninja startup, log I/O, child Python interpreters, file access, trace writes and exit. Edits, setup and oracle checks are outside the timer. CPU is the change in child user plus system time reported by getrusage, subject to platform accounting for descendants. There is no cache reset, CPU affinity or fixed-load guarantee. Tiny commands emphasize process and filesystem overhead. Do not infer matched kernel performance from these measurements.

A Give comparison needs a persisted notion of target freshness and command identity, shared predecessor execution, conditional invalidation after publication, and explicit stale-output and retry semantics. Pure arithmetic equality alone cannot decide whether an action ran, was skipped, failed, or changed a file. This benchmark has no Give port and covers neither dynamic dependency discovery nor compiler throughput.

All workload code and inputs are original. No upstream code or binary is bundled. The tested [Ninja](https://github.com/ninja-build/ninja) executable comes from the [scikit-build Python distribution](https://github.com/scikit-build/ninja-python-distributions) version 1.13.0, which reports `1.13.0.git.kitware.jobserver-pipe-1`. Ninja is Apache-2.0 licensed. See the distribution’s notices for its packaging. The [Ninja manual](https://ninja-build.org/manual.html) describes rule dependencies and restat.

See also [multi-output publication and retry](MULTI.md).
