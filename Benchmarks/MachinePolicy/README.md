# Offline worker-limit advisor

Given one plan and matched trials at several worker widths, which **measured
width** should the host try within its current budget? The advisor emits a JSON
hint. It never calls providers, inspects the local CPU count or changes the plan.

## Reproduce from the repository root

Use .NET 10 and Python 3.10+ for the checks. Everything needed for replay is local.

```sh
m=Benchmarks/MachinePolicy
dotnet build -c Release -m:2 --artifacts-path tmp/artifacts "$m/MachinePolicy.csproj"
policy=tmp/artifacts/bin/MachinePolicy/release/MachinePolicy.dll
plan="$m/fixtures/encode.json"
dotnet "$policy" advise "$plan" Encode "$m/fixtures/unique.json" 8 0
dotnet "$policy" advise "$plan" Encode "$m/fixtures/unique.json" 8 1
python3 "$m/check.py" "$policy" > tmp/policy-check.json
```

The last two arguments are an explicit worker ceiling (1–256) and CPU price
(0–1000). Price 0 minimizes elapsed time. Price 1 charges one additional
nanosecond per nanosecond of process CPU. The same plan and workload above
give hints of **8** and **4** workers respectively. A ceiling of 3 selects
2 for elapsed time because 3 was never measured.

## Contract and constraints

Accepts a raw v1 or v2 [PlanDocument](../../Experiments/Computation/PlanDocument.cs)
or the `document` inside `give.inspect.v1`. Inspection annotations are ignored.
Use `dotnet "$policy" fingerprint "$plan" Encode` to obtain the lowercase
SHA-256 of the selected named export serialized alone via PlanDocument.Write
in UTF-8 with LF line endings. A change to operation names, edges or order
invalidates the profile. The hash cannot identify a changed provider or machine.
Keep each profile specific to a workload, backend, host and measurement protocol.

See [a training profile](fixtures/unique.json). In `give.profile.v1`, each
sample records requested `workers`, actual peak active workers `peak`, wall
`elapsedNs`, aggregate process `cpuNs` and `stageNs` keyed by **every Apply
slot ID**. Use integer nanoseconds and zero for an unexecuted operation.
For `scope: "stream"`, [StreamPlan.Create](../../Experiments/Computation/StreamPlan.cs)
must accept the body. The four phases are timed sequentially over the stream.
For `scope: "invocation"`, per-slot elapsed times may overlap. Only the overall
worker hint applies to general invocations.

* Exclude widths over budget, those with fewer than three trials and multi-worker
  requests that never observed more than one active worker. Fail if none remain.
* At each width take the median of paired `elapsedNs + cpuPrice * cpuNs`.
  Prefer the smallest eligible width within one median absolute deviation
  of the lowest score, using that best width's deviation. This tie rule makes
  close choices less aggressive. It provides no statistical confidence interval.
* `give.policy.v1` reports candidate scores, exclusion reasons, the largest
  measured phase and each phase's median saving relative to one worker when
  available. The largest phase can include waits and synchronization. It does
  not establish the dependency critical path. See [Optimizer](../Optimizer)
  for the complementary graph-only analysis.
* Only the pure project and guarded transform stages of a verified stream
  receive bounded map hints. Decision and commit retain resource order. Guards,
  selected operands, After gates, grouped predecessors and completion roots
  stay in the plan. Resource predecessors precede guards, while After applies
  after successful guards. Runtime limits on grain, memory and actual worker
  availability still apply. Per-phase medians cannot justify mixing stage
  widths into a schedule that has never run.

## Archived measurements and limits

The included plan comes from [Encode](../Dedup/Rules.msf). The [scaling
driver](../StreamParity/scale.py) checked CIL outputs against a verified
Dedup matrix before recording timings. These are exploratory Track B encoder
times, excluding process startup and subsequent verification. The source
expresses item dependencies. The runtime maps pure stages across items. The
host supplies chunking, hashing, the index, compression and archive I/O.
This experiment measures no new compiler or scheduler speedup.

The bundled fixtures contain timing summaries only. See [input provenance](../DedupReference/README.md)
for the generated unique, aligned and zeros controls and the PARSEC simdev input.
The fixture uses the Give schema identifiers. Only the schema spelling and
resulting plan digest changed in the plan and training profiles. The samples
and held-out observations retain the recorded values.

The archived scaling file did not contain an export digest. [extract.py](extract.py)
pins that file and the associated plan separately. To reproduce the split with
the original archive, pass `python3 Benchmarks/MachinePolicy/extract.py
PATH_TO_SCALING_JSON tmp/fresh-profiles` with a fresh output directory.

For each workload and explicit width, training uses the first four shuffled
blocks. The final three blocks are stored separately in `holdout.json`.
The check obtains all eight hints before loading those rows and compares
against every measured width, including excluded ones. At ceiling 8 the replay gives

| Workload | Elapsed only | Elapsed + CPU |
| --- | ---: | ---: |
| unique | 8 | 4 |
| aligned | 4 | 1 |
| zeros | 1 | 1 |
| simdev | 8 | 4 |

Seven choices matched the lowest held-out median score. For aligned elapsed
time, width 4 trailed width 8 by 18,084 ns. On unique, width 8 saved about
70 ms in the transform phase compared with one worker while projection was
about 0.21 ms slower. The archived repeats support a retrospective replay on
one setup. Collect fresh matched trials before deployment on another machine.

## Choosing a schedule and width together

[recommend.py](recommend.py) replays one checked
[rolling.py report](../StreamParity/rolling.py) at a time. It selects a measured
CIL encoder configuration offline. It never executes providers or changes
the plan, compiler, scheduler or machine limits. The original `advise` command
above still handles the earlier disjoint-stage profiles. Rolling stages may
overlap, so their summed durations cannot serve as elapsed time.

After the Release build above, run the following from the repository root.
The tests generate their own synthetic controls and require no measurements.

```sh
m=Benchmarks/MachinePolicy
policy=tmp/artifacts/bin/MachinePolicy/release/MachinePolicy.dll
python3 -B "$m/test_recommend.py" -v
```

For new measurements follow the [StreamParity build and preparation
steps](../StreamParity/README.md#compare-the-stream-policies), then run

```sh
python3 -B Benchmarks/StreamParity/rolling.py --workers 2 8 --repeat 7 > tmp/comparison.json
python3 -B "$m/recommend.py" "$policy" "$m/fixtures/encode.json" tmp/comparison.json \
  --machine lab-host-1 --profile release-default --limit 8 --holdout 2 --cpu-price 0 1 \
  > tmp/recommend.json
```

Supply distinct machine and profile identifiers for different machines,
runtime settings and builds. The capture identifies OS, architecture, CPU
count, SDK, runtimes, zlib and binaries. It lacks a unique host ID, a complete
runtime configuration and a cryptographic link from the binaries to the
plan. Keep the matching build and plan together. The tool checks the canonical
`Encode` fingerprint against the reviewed fixture and records the report
digest. Use `--report-sha256` with a separately trusted digest to pin a capture.
It cannot authenticate a manually relabeled report. See
[DedupReference](../DedupReference/README.md) for upstream provenance and
input licensing. The replay reads JSON only and redistributes no input data.

### Reading give.rolling-policy.v1

* Each workload keeps its input, native archive and decision hashes. A block
  must contain all four schedules at every measured width and one native
  control. A repeated or incomplete block, changed work counts, missing CPU
  time or failed verification invalidates the report. Only Track B managed
  open-through-close encoder times enter the scores. Native controls and
  process durations have different timing boundaries.
* Reserve the last `--holdout` complete blocks (default and minimum two).
  Fit on at least three earlier blocks. For each schedule and width, take
  the median of paired `encode_ns + cpuPrice × cpu_ns`. The default prices
  are 0 and 1. CPU comes from the encoder's process CPU counter around the
  timed region. Workload CPU totals count each measured CIL trial once,
  including candidates over the limit, across all prices.
* Consider only widths within the explicit ceiling. Within one training
  median absolute deviation of the lowest median score, take the narrowest
  width, then the lowest score, then alphabetical schedule. `bySchedule`
  gives separate width picks if the caller has already chosen a schedule.
  Lower observed peak concurrency remains valid for a measured configuration.
  A window may run entirely inline. `peakWorkers` is the maximum reported
  concurrency and `cpuPerWall` is the median paired CPU/elapsed ratio.
  Neither measures physical core occupancy.
* A choice is `stable` when omitting each training block in turn leaves
  the choice unchanged. Inspect the vote counts, range and MAD. These
  describe sensitivity, without giving a confidence level. Holdout regret
  is the selected median score minus the lowest eligible held-out median.
  No held-out score influences a choice. The tests deliberately reverse
  winners in the reserved blocks to check this separation.

### Retrospective check

The Round 21 report and original plan are separate local archives. Replaying
them requires the original reader and schema. Their SHA-256 digests are
`a4f44acbe61a27b4c289f36c4364d84583ece5709318d6c0916f28f3a57cafbb` for the
report and `489094fcbe462bca510772585fb0254a1fc01b678c1e40934457020ca69aa758`
for the canonical Encode export.

The pinned five-block report contains 160 managed encodes and 20 native
controls. Training used blocks 0–2 and evaluation used 3–4. The table shows
held-out median wall and CPU milliseconds for each training pick. The
width is the requested limit. Only simdev is an official PARSEC input.

| Workload | Elapsed pick | Wall / CPU ms | Elapsed + CPU pick | Wall / CPU ms |
| --- | --- | ---: | --- | ---: |
| simdev | owned 8 | 16.86 / 43.31 | window 2 | 23.97 / 34.45 |
| unique | owned 8 | 48.07 / 194.02 | adaptive 2 | 73.80 / 122.22 |
| mixed | window 8 | 37.28 / 75.46 | adaptive 2 | 43.39 / 56.69 |
| zeros | window 2 | 10.09 / 10.21 | window 2 | 10.09 / 10.21 |

Seven of eight picks matched the lowest held-out score. For mixed, adaptive 8
beat the elapsed pick by 107,250 ns (0.29%). For unique, removing one training
block switched the CPU-priced pick to window 2 in two of three trials.
For zeros, window peaked at one active worker at both requested widths.
The managed encoders spent 6.77544 CPU seconds in training and 4.513615 in
evaluation. Two held-out observations on one host under uncontrolled load
support an exploratory hint only. Remeasure before adopting a default.
