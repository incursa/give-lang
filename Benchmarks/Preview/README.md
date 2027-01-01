# Give Developer Preview measurements

Start with the [integrated findings](Integrated.md) and [release observations](release-evidence/). Both scorecards compare the same work across deployments and each deployment against itself at the start of this run, `8c23050fee40cbcdc9744336b7badf5eb8dc5639`. The original [findings](Results.md) and [observations](evidence/) through `de28bc609f3a346872147353d97a59aa8643a417` predate the editor and console integrations. The integrated comparison through `82371e0` includes them. Each new compiler study keeps its own revision labels and freshly measured controls.

## Reading the overview

**North Star coverage** uses the [published targets](../../NORTH_STAR.md). Expand a comparison for each family's ratio in runs A and B. Each family gets one vote per category, based on the median of its predeclared case ratios in each run. “Met” requires that same family to clear the limit twice. “Miss” means it missed twice. Split results remain in the denominator. The overview requires at least five independent families per category and 80% repeat passes. When the split votes could change the outcome the result is inconclusive. A shortfall in coverage leaves the category ungraded. Service p95 is shown by worker count at equal offered load. Its family median can hide an individual miss.

**Application performance** answers how long a complete job takes, including process launch and shutdown. Select Native AOT or CIL JIT. Divide each case's median time by the corresponding reference time, then take the median within each family and the median of those family values, separately in each run. A ratio of 1.10 means Give took 10% longer. Green and red require a difference beyond 10% in the same direction twice. Yellow is within 10% twice. Gray indicates a change of band. The tilde flags dispersion in a case or its reference. The table includes those cases. This descriptive summary mixes hosts, workloads and references, including the Python launcher for DuckDB. It cannot establish language speed or a steady-state target.

The original 47 launch measurements yield 30 shared cases across ten families. The overview lists all exclusions, including four JIT scheduler controls, ten interpreter-only jq rows and three additional ripgrep comparisons against the same host. Only 28 cases also have baseline history. The Since baseline count compares the same deployment to its earlier revision. Open “How this differs” to reconcile the totals across all clocks. The JSON field `overview` contains the family ratios, case indices, exclusion reasons and milestone counts. Later emitter experiments and independent campaigns keep their own revision identities.

## Rebuild the report offline

From a clean checkout use Python 3.10 or later. No NuGet cache, benchmark binaries or network access are needed. Choose new output paths each time.

Replay compares the drivers and scorecards with the original byte digests.
The [checkout rules](../.gitattributes) keep those files at LF on Windows too.
The [Period driver](Domain/measure.py) uses the command supported by the
measured revisions. Keep it unchanged. To test the current compiler, run
`python3 -B Benchmarks/Preview/check.py` with .NET, Node and a POSIX shell.
It uses `compile-plan --target cil,wasm` and checks both outputs against the
same labeled queries as the C# control. It writes no benchmark evidence.

```sh
mkdir -p tmp
python3 -B Benchmarks/Preview/test_report.py
python3 -B Benchmarks/Preview/diagnostics.py --json tmp/diagnostics.json
python3 -B Benchmarks/Preview/survey.py --json tmp/survey.json
python3 -B Benchmarks/Preview/survey_repeat.py --json tmp/survey-repeat.json
python3 -B Benchmarks/Preview/report.py tmp/give.html --json tmp/give.json
python3 -B Benchmarks/Preview/report.py tmp/integrated.html --evidence Benchmarks/Preview/release-evidence --json tmp/integrated.json
python3 -B Benchmarks/Preview/release_repeat.py > tmp/release-repeat.json
python3 -B Benchmarks/Preview/period_pair.py > tmp/period.json
```

Open `tmp/integrated.html` or `tmp/give.html` in a browser. Each file is self-contained. The integrated report adds **Period & retests** for the later checked compiler and the longer empty-stage and jq probes. Select a Period case to see all the implementations, expand measured samples or download all the case comparisons in one CSV. The original report retains the Dense and historical views. **Across deployments** shows one revision. The deployment selector chooses the denominator for each row, including the matching C# runtime or the compiled C Wasm module where applicable. **Since baseline** shows the change for that same implementation and clock in two measurements made in opposite orders. Select **Reference** there to check for host drift. Use **Worse in both runs** to see persistent signals. Select a measurement to inspect its sample counts, dispersion, work boundary and source files. **Save CSV** exports the filtered selection, its denominator, both ratios and revision IDs. The **Engineering targets** page includes every qualifying case. A gray cell has no comparable ratio.

Use `tmp/diagnostics.json` for the stage, UTS and Dense follow-ups, including deployment identities, elapsed time, CPU and peak RSS for each Dense run. The separate `tmp/survey.json` contains the [historical survey comparisons](Protocol.md#broader-historical-survey). These include additional experiments with shorter runs. Their boundaries, work checks and dispersion flags stay separate from the primary scorecard. The [scan and copy retest](survey_repeat.py) reports each fresh process median and the median of those results in `tmp/survey-repeat.json`.

**Historical survey** keeps its own eligibility rules. The [public subset](evidence/survey/) excludes Task Bench and retains 585 series across 26 families in each run. Filter by family, search term or comparison status. Selecting a case shows the four sample vectors. The increase filter includes noisy series, even when the study requires another run before interpreting a difference. Open a retest panel to see the 17 fresh process medians for each arm. **Save CSV** exports the series in view with both revision IDs, medians and comparison status.

If the later Dense captures are present, **Dense follow-up** opens the separately measured CIL experiment. Switch the number of pairs and choose elapsed time, process CPU or peak RSS. The charts share a scale across A and B. Expand the samples and identity sections to inspect the comparison. Select **1 pair** for the additional 100-launch Native AOT retest when present. Return to **Compare** for the original measurements.

With Node, Playwright and its Chromium browser already installed, `node Benchmarks/Preview/browser.cjs tmp/give.html` checks offline behavior, both comparison modes, filters, navigation, export and mobile layout. An optional second argument chooses a screenshot directory. Set `CHROME` to select a local Chromium executable. Browser testing uses no local user profile.

## What was verified

- [Protocol](Protocol.md) and [original matrix](../../Experiments/DeveloperPreview/Matrix.md) describe the timing boundaries and evidence needed for each claim. [Project](Project/) reproduces the 100,000-line application and edit.
- [Campaign](campaign.py) records source archive and driver digests, timed phase intervals and raw file hashes. [Evidence checks](evidence.py) reject inconsistent host, version, workload or acquisition order. [Work checks](audit.py) verify the expected controls, demand, response mix, ordered publication, failures, checksums and edits before [metric extraction](metrics.py).
- Each run directory contains the original four scorecard inputs, a manifest and gzip-compressed JSON observations for the other protocols. The corresponding `launches/` file retains individual process observations, including excluded warm-ups. [Launch verification](launches.py) matches the measured clocks to the original summaries and checks work and block identities. The archived launch JSON replaces the absolute lab directory with `@LAB@` and preserves the original file digests. Rehash the original files inside the retained lab for byte-level verification of the unmodified captures.
- [Report tests](test_report.py) check ratio orientation, thresholds, tails, family grouping, changed observations, missing data, observer effects and malformed evidence. The [original scorecard comparator](../Scorecard/) also checks repeat compatibility. Hashes establish consistency with these local captures. They do not independently establish provenance.

## Capture the same comparison again

This is a separate, machine-specific operation. Use a trusted local Git checkout containing both measured revisions. The timing drivers are the versions in `967042c5b298dd64b119e3baf3441e5b754a1c51`. Use one driver at a time and keep all work directories and source archives until verification finishes. Expect substantial scratch space. These private measurements and reference inputs stay local.

Supply the following prerequisites as absolute paths or environment settings. The computer used for this capture ran macOS on Apple silicon with the .NET 10.0.302 SDK, Apple Clang 21, Python 3.14.2, Node 25.2.1 and Rust 1.90. It had jq, FFmpeg, libomp, a cached Cargo registry for the locked Rayon build and a `wasm-ld` supporting multivalue results.

| Setting | Local input |
| --- | --- |
| `SCORE_CACHE` | [ScoreCapture cache](../ScoreCapture/) with the BOTS source archive, PARSEC reference inputs, binaries, manifests and both .NET caches |
| `LAB_CACHE` | [ScoreMore cache](../ScoreMore/) with UTS, fclones, its build record and the seven [pinned packages](../ScoreCapture/packages.json) in `native-aot-packages` |
| `DUCKDB_WHEEL` | The pinned [DuckDB 2.0.1 arm64 wheel](../Rollup/) for Python 3.12+ |
| `NINJA` | Path to the same [Ninja](../Ninja/) binary in every arm |
| `WASM_LD` | Absolute path to the WebAssembly linker used with Clang |
| `NUGET_PACKAGES` and `GIVE_NUGET_SOURCE` | A writable local cache populated with the pinned .NET 10.0.16 packages and a local feed directory. The directory can be empty when every package is cached. |

Run in the repository root with Rust 1.90 selected and the above settings exported. The observed order is baseline A, preview A, preview B, baseline B.

```sh
set -eu
export GIVE_RUNTIME_VERSION=10.0.16 CARGO_NET_OFFLINE=true MSBUILDDISABLENODEREUSE=1
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/give-bench.XXXXXX")
git archive -o "$work/base.tar" 8c23050fee40cbcdc9744336b7badf5eb8dc5639
git archive -o "$work/new.tar" de28bc609f3a346872147353d97a59aa8643a417
measure_give_arm() {
    python3 -Bu Benchmarks/Preview/campaign.py "$work/$1.tar" "$work/$2" "$work/evidence/$2" \
        --score-cache "$SCORE_CACHE" --lab-cache "$LAB_CACHE" --wheel "$DUCKDB_WHEEL" --ninja "$NINJA"
    python3 -B Benchmarks/Preview/launches.py "$work/$2/lab" "$work/evidence/$2"
}
measure_give_arm base baseline-a
measure_give_arm new preview-a
measure_give_arm new preview-b
measure_give_arm base baseline-b
python3 -B Benchmarks/Preview/report.py "$work/scorecard.html" --evidence "$work/evidence" --json "$work/scorecard.json"
```

The capture uses archive-specific release programs and checks. [The wrapper](capture.py) supplies the verified source revision to two historical scripts that pinned their study revision. [Additional controls](extras.py) use the original CPU, jq, StageProbe and Ninja protocols. [Resources](resources.py) and [scaling](scaling.py) use previously validated deployments. The new [domain](Domain/measure.py), [service](Service/drive.py), [demand](Demand/measure.py) and [edit](Project/measure.py) measurements run from the preview archive alone. The baseline predates these capabilities. The layout deliberately separates their first measurements from revision comparisons.

Follow the [remaining protocol](Protocol.md#follow-up-diagnostics) to capture the diagnostic runs and the historical survey. Run `report.py` again with new output names when they finish. It detects the supplemental observations automatically. Each section verifies its own inputs before display.

## Repeat the integrated measurements

For the later full run use the same shell settings, caches and four-arm commands above in a new `work` directory. Use `82371e06f5bf3cbec84e5749ab8cd8cee6db2c8d` for `new.tar`. Keep all four working copies for the [longer probes](Protocol.md#recheck-after-integration). The following commands use the same Apple silicon toolchain as the captures. The [Period comparison](period_pair.sh) builds both archives in turn at the same absolute path so the debug-symbol path in the C# reference DLL also matches. It starts from the original measured revisions in the local Git history. The entire sequence needs exclusive use of the timing host.

```sh
for name in baseline-a preview-a preview-b baseline-b; do
    ln -s "$work/$name" "$work/r-$name"
done
python3 -B Benchmarks/Preview/release_repeat.py --evidence "$work/evidence" --capture "$work" \
    --scratch "$work/repeat-build" --file "$work/evidence/repeat.json.gz"
sh Benchmarks/Preview/period_pair.sh
```

The last command prints the path to a fresh `period.json.gz`. Copy that file into `"$work/evidence"` to include it as a separate study, then run the [report builder](report.py) with that directory as `--evidence` and a fresh HTML filename. The [Period replay](period_pair.py) requires the pinned SDK, runtime, Node, Clang, linker, input and original artifacts in the archived comparison. The two reports keep their own source and clock identities.

When sharing a checkout with other workers, run the timing commands under the common lock. For example, put the capture commands in a local script and run the following from the repository root.

```sh
mkdir -p tmp/give-preview
python3 -B -c '
import fcntl, subprocess, sys
with open("tmp/give-preview/measure.lock", "a") as lock:
    fcntl.flock(lock, fcntl.LOCK_EX)
    subprocess.run(["sh", "-eu", sys.argv[1]], check=True)
' "$work/capture.sh"
```
