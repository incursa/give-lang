# Additional controls and comparison slots

These controls supplement the [exploratory Quote baseline](README.md). The [additional repeat policy](Repeat.md) is frozen before the next measurement. No new timing data accompanies these controls.

## Separate true suspension and independent admissions

[extra.py](extra.py) uses the ordinary [MatchedMore job](../MatchedMore/Driver.cs) and its [independent oracle](../MatchedMore/model.py). It replaces only the driver entry point, omitting all clocks. Only the Directory and Balance workloads run. Start from a prepared Quote build directory with no extra/ subfolder. In the same extraction run the following while no lab hold is active.

~~~sh
python3 -B Benchmarks/ServiceFollowup/extra.py "$out"
python3 -B Benchmarks/ServiceFollowup/test_pair.py
~~~

The [baseline checks](evidence/b100aeb.controls.json) record both routes and all 18 exact work and trace digests. Each arm consumes the same IDs. On b100aeb, Directory used the typed sequence with three providers and Balance used the frame because of independent admissions. Both arms returned the expected results with cached and fresh completed tasks. For each held case the first provider created an incomplete task. Before releasing it the driver required an incomplete export and the expected admissions.

- In 2,048 suspended Directory invocations the second read waited for the first to settle. Failure at the third request suppressed the dependent callbacks. The trace ended after two replies.
- In 2,048 suspended Balance invocations both reads had started at release. Holding the other side, failing both sides and reversing which fault settled first still reported both faults in dependency order after two replies.
- Both paths issued zero callbacks under pre-cancellation. The original Quote and AsyncBench controls cover a denied faulty lookup, skipped work, serial parse failure and independent JSON reads. No deliberate latency, timer-based admission or simulated network condition contributes to the 18 cases.

## Paired scheduling

Use the exact original baseline directory, including binaries, fixtures, archive and pins. The pinned runtime and Quoting library, inspection and work reproduced on clean build. The driver builds and some compiler binaries had different hashes on clean extraction. The paired runner deliberately requires the original binaries for the additional repeat. Preserve them.

Use the same baseline harness to build a candidate in a separate private extraction of its own revision archive with a distinct full revision ID. Pin and check the candidate before requesting a slot. An unsigned overlay on a baseline archive needs separate provenance and must not be labeled as a different signed revision. Both builds use the same pinned .NET packs and offline instructions in the README. Run the plan from the baseline harness.

~~~sh
lab=Benchmarks/ServiceFollowup
python3 -B "$lab/paired.py" "$out" "$archive" --candidate "$candidate" "$candidate_archive"
~~~

With no candidate this checks the additional baseline repeat alone. Without an approved output path the command only validates pins and lists phases. After an explicit slot grant, choose a new output path and supply the external shared lock and active hold marker. This command owns the single shared flock. Do not wrap it in another lock.

~~~sh
python3 -B "$lab/paired.py" "$out" "$archive" --candidate "$candidate" "$candidate_archive" \
  --lock "$lock" --hold "$hold" --approved-output "$dest"
python3 -B "$lab/capture.py" verify "$dest/candidate/evidence.json.gz" \
  --against "$dest/baseline/evidence.json.gz"
~~~

The runner records CPU load and rechecks pins while locked. It runs both preflights, then baseline A, candidate A, candidate B, baseline B. An interrupted or invalid run leaves raw launch logs and blocks the comparison. Candidate and baseline files stay in separate fresh directories. Retain both bundles, arm changes, first-call and warm distributions, per-arm allocations, failed runs and all noise flags. The held controls are checked separately and never timed by this command.
