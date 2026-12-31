# Balance · independent admission checks

[Protocol](Protocol.md) · [Matched implementation](Matched.cs) · [Untimed checks](Checks.cs) · [Driver builder](build.sh) · [Validation and replay](campaign.py)

The baseline and candidate execute the same four-slot [Balance](../MatchedMore/Flows.msf) computation. Two independent CLR imports receive the same account. The returned asset and offset are added. The planned computation digest is b7bd5882dd14ef85e35eada2d9b9617978307a3feaeaced67e8282a5b2b8d5b2 in both builds. The baseline inspection reports the general asynchronous frame, with object array length 3, slot array length 5 and lazy cell limit 4. The candidate reports an independent integer pair with all three counts zero. Those inspection fields are implementation choices, not measured allocations.

The direct C# reference is copied verbatim from [MatchedMore](../MatchedMore/Driver.cs). The driver builder reuses the [Slot 04 caller](../ServiceLatency/Program.cs), including the providers, pre-release assertions, response digest, clocks and allocation counters. It narrows the entry point to Balance and adds arm selection and an untimed control entry. The matched arm uses handwritten C# with five logical async boundaries. Both controls call the same CLR delegates as the emitted service. Trace support in the matched arm uses a renamed copy of the runtime recorder because the writer is internal. The absence of tracing during timing does not remove the normal checks for an active scope.

## Reproduce preflight

Use two isolated extractions of b100aeb with the overlays in the [protocol](Protocol.md). The compiler owner supplies the overlays separately. Prepare both outputs as in [ServiceLatency](../ServiceLatency/README.md) through the ServiceFollowup build, controls, extra.py and capture.py pin stages. The historical latency executable need not be rebuilt. BASE must contain the pinned Slot 04 candidate compiler and MatchedFlows.dll. Each work directory needs the same pinned local feed and .NET 10.0.302 SDK. Supply absolute paths, including a new manifest file.

~~~sh
dir=Benchmarks/ServiceBalance
python3 -B "$dir/test_campaign.py"
sh "$dir/build.sh" "$BASE"
sh "$dir/build.sh" "$CANDIDATE"
python3 -B "$dir/campaign.py" --baseline "$BASE" --candidate "$CANDIDATE" \
  --common "$SEQ" --patch "$PAIR_FIVE" --pins "$PINS"
~~~

Checks exercise tracing off and on. Each of the three arms runs 20 scenarios per trace setting and deployment, covering cached completions, integer wraparound, pending left and right, two pending at once, reversed release, pre-cancellation, cancellation during drain, single and dual failures, synchronous throw, null task, foreign cancellation, context changes, failure with a pending sibling, cancellation followed by failure and a repeated delegate. All 480 checks compare expected outcomes. In particular a synchronous first throw suppresses the sibling in direct C# only. Other checks confirm both provider calls are outstanding before either release and the task cannot settle with a sibling still held. Each of the 24 full traces covers 2,048 requests. The gate compares exact ordered responses, events, work counts, input digest and host runtime markers.

## Authorized collection and offline replay

Only after a dedicated slot is granted, supply the frozen manifest digest, a fresh destination, the real shared lock outside the extraction and the active reservation file. Preserve partial output on failure. Collection checks pins both before and after, under the lock.

~~~sh
python3 -B "$dir/campaign.py" --baseline "$BASE" --candidate "$CANDIDATE" \
  --common "$SEQ" --patch "$PAIR_FIVE" --pins "$PINS" --manifest-sha256 "$PIN_SHA256" \
  --approved-output "$DEST" --lock "$SHARED_LOCK" --hold "$HOLD"
python3 -B "$dir/campaign.py" --replay "$DEST/evidence.json.gz" --sha256 "$BUNDLE_SHA256"
~~~

Only replay is required for archived data. The summary includes raw block statistics, allocation changes, C# controls, order groups and within-build contrasts. Balance admits both reads before release and never starts another top-level request before the previous one settles. No conclusion about parallel CPU scaling or latency under load follows from this setup.
