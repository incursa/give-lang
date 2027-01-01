# Give performance history

The [public subset of the 23d51f5 baseline](baselines/23d51f5-public.json) contains 585 metrics across 26 families. It omits Task Bench results and evidence digests that no retained metric uses. Every included metric keeps its original samples, work description and input and evidence digests. The subset has its own checksum. The source revision, archive digest, survey driver pins and host describe the original capture.

The [survey guide](../Survey/Series.md) explains which commands require the original machine, cached assets and native tools. Use the same survey overlay for both revisions. Preserve the raw capture directory separately for re-extraction. A comparison against a full run lists Task Bench metrics as added. Keep those runs and their reports private.

## Replay historical results

From the repository root on a POSIX system, run
`python3 -IB Benchmarks/History/replay.py`. This runs the [offline checks](verify.sh)
without a compiler, network access or new measurements.

Some measured drivers include their own source digests. Others look up
assembly names, commands and schema identifiers as recorded by the original
toolchain. The [source snapshot](capture-sources.zip) contains 139 text inputs,
including those readers and the runtime callback trace source. The runner checks
the archive digest before using any reader. It stages the inputs under `tmp`,
reads the captured data and expected reports from this checkout, and removes
its temporary copy when finished. The original archives, results and receipt
checks remain unchanged.

To repeat an individual historical check, stage a new directory first.
For example, to verify the scorecard, run

```sh
mkdir -p tmp
python3 -IB Benchmarks/History/replay.py --prepare tmp/recorded
(cd tmp/recorded && python3 -B Benchmarks/Scorecard/test_scorecard.py)
```

Use the staged copy only for offline replay. Run current builds and correctness
checks in the normal checkout. Keep the original measurements and the source
snapshot together when copying a study.

## Compare a later revision

After a [survey](../Survey/Series.md) in a fresh source archive, run the following commands from the checkout containing the baseline. Set RUN to the extracted working directory. Use a new output name per run. The HTML report is offline and searchable. Expand a case to inspect its work and individual samples.

```sh
set -eu
: "${RUN:?Set RUN to the completed survey directory}"
mkdir -p tmp
h=Benchmarks/History
python3 -B "$h/history.py" freeze "$RUN/tmp/series.json" "$RUN" tmp/candidate.json
python3 -B "$h/history.py" compare "$h/baselines/23d51f5-public.json" tmp/candidate.json > tmp/changes.json
python3 -B "$h/report.py" tmp/candidate.json tmp/candidate.html
```

Run `python3 -B Benchmarks/History/test_history.py` to exercise the checks without launching timing jobs. Use `report.py` on a frozen baseline or a raw survey. The comparison also accepts either form. Freezing rehashes evidence and survey files before writing a new snapshot. Its internal hash detects accidental edits. Store the snapshot in a trusted revision for provenance. Any local JSON alone can be forged.

## Reading a comparison

* No cross-variant ranking. A metric ID includes the family, case, implementation, configured budget, measurement boundary and unit. A new ID is added or missing. Any host, driver, work or input digest change makes a match incompatible.
* Only eligible rows with five or more observations can trigger a flag. Exclude descriptive observations from gates. Repeat rows with sample CV above 10% or observed range above 25% of the median. The first baseline has 426 eligible rows, 29 flagged for variation.
* The default threshold is a 10% median cost change. Use `--percent` to change it. Positive means more time or bytes. The ranges must be disjoint for a possible regression or improvement. Overlap at threshold or a change from a zero baseline calls for a rerun. Confirm a flag with an independent capture and check the machine load, provider and runtime builds before attributing a cause.
* The comparator exits successfully for a valid report. With `--fail-on-regression`, a possible regression exits 1. Invalid evidence exits 2. CI runs deterministic fixtures and checks the archived data. Actual timing runs belong on the measurement host.
* A process measurement includes startup, whereas PARSEC ROI measures encoding after input preload through output close. Its CPU measurements sum thread time. Compare native PARSEC with the matched Native AOT row for the same cuts and input. Treat JIT as a separate deployment. FFmpeg and jq CLI rows have different host work and remain descriptive. See [the driver list](../Survey/series-cases.txt) for the other workloads.

The revision identifies the historical measurement. Its source archive isn't part of the public Git history.
