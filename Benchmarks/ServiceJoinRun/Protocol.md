# Slot 25 · Balance single-pending join

This locks the [cold protocol](../ServiceJoinCases/Protocol.md) for one separately authorized run. The primary outcome is Give join03 / Give stage27 batch time for asset-held with a cached Offset, reported separately for JIT and Native AOT. Managed bytes per request are a separate outcome. Both-held and completed controls can show harm. Keep all six cases even when they disagree.

## Inputs and admission

The two runtime sources differ only by the proved join03-production.patch. Both target the same emitted Balance from MatchedFlows. The source SHA and tool pins, offline feed, production recipe, inputs and schedule are in the cold protocol. Use its environment and private layout. Stage27 proof b74f3b33 and the independent SHA256SUMS e790b8bb gate 184 Dual and 1,728 independent matching outcomes in each build. That formal gate is separate from the four caller checks.

The linked callers keep the Slot 23 C# code. Matched C# starts Asset then Offset, isolates provider calls and preserves the cancellation, exception, trace and drain policy. Its original WhenAll remains in place for pending tasks. It implements the service policy without reproducing Give's internal Claim, Capture or Join machinery. Direct C# is the ordinary control and can differ on rejection and ambient state. The unchanged ServiceBalance checks assert those distinctions. Matched C# is the policy comparator for these cases. These fixtures do not prove equivalence on every possible provider.

The original 2,048 input IDs and arithmetic remain unchanged. Check every trace, task kind, count and output in a cold process and use another process to check the untraced work digest. Each deployment runs 120 exception, trace, cancellation and ordering controls plus 18 traced and 18 plain cases. Task identity tests happen only during the traced checks. The two fresh-task cases intentionally have the same events as their cached counterparts. Provider counts and reference checks distinguish them.

Freeze one JIT caller, changing only the runtime in the second deployment. Link AOT serially, once per runtime. Record all file hashes including symbols. Check the native compiler response files for the exact caller and service references. For these two PE inputs also compare the bytes in .text preceding CLR metadata. The full caller input hashes differ, including the embedded per-build PDB paths. This region check does not establish native code layout equivalence. The admission pins are intentionally specific to this build. A new build with different AOT or symbol bytes requires a new review. Replaying archived records requires neither builds nor deployments.

## Reporting contract

Use the exact e6c6578c schedule of 864 serial launches in 12 blocks. Each odd block is followed by its complete reverse. The six arm permutations each lead one odd block. No pilot or extra repeat. One advertised processor, tiered compilation off, .NET 10.0.16 self-contained osx-arm64, JIT and AOT separate. Host snapshots bracket each block. Preserve stdout, stderr, exit code, order, UTC from the host and any failed row. The first failure ends the run. Do not infer duration from wall-clock timestamps. Startup is excluded.

Use the original ServiceLatency batch implementation. Separate the first pass, four warm passes, 16 batches of four passes each, a diagnostic elapsed pass and empty-clock readings. On held cases append a separate diagnostic pass measuring from the return of the incomplete service task through controlled release and GetResult, including the release checks and settlement work. The elapsed diagnostic starts before invoking Balance. Neither series is subtracted from or added to the other. No pending series exists for completed calls. Diagnostics use different passes and have no effect on the batch allocation and CPU counters. Inline release deliberately adds no wait. This does not characterize an asynchronous network delay, offered load or p95.

Report the per-process median batch mean, aggregate throughput, process CPU and managed bytes per request. Keep absolute values, the 12 paired ratios, ns and byte differences, sorted positions 3 and 10, extrema and odd/even medians. Report candidate vs control for each arm and Give vs both C# callers on each build. Use the 5% screen and possible-slowdown, order-split and control-drift flags in the cold protocol. A C# flag signals contamination risk. Keep all adverse screens. Suppress CPU ratios under 100 total CPU microseconds on either side. Flag an individual diagnostic when its median is below ten times the empty median, the empty median is zero or any observed duration is zero. No individual timing ratios. Avoid cross-slot causal claims.

## Reproduction and offline audit

Start in the private stage27 tree after applying the cold and final harness deltas. The following commands require the cold protocol environment, including its gate function. W/src and W/trial hold the original production inputs. PREVIOUS points to the admitted JIT-only fixture directory. PROOF is proof27.log, VERIFY contains the independent SHA256SUMS and ARCHIVE is the pinned Slot 23 ordinary evidence. Use the existing approved OpenSSL and Brotli library paths during local Native AOT linking. Build only in an authorized native slot.

```sh
J=Benchmarks/ServiceJoinRun
LAB="$W/locked"
gate python3 -B "$J/build.py" --archive "$ARCHIVE" --previous "$PREVIOUS" \
  --proof "$PROOF" --verify "$VERIFY" --feed "$W/feed" \
  --stage "$W/src/tmp/prod27" --trial "$W/trial/tmp/prod27" --out "$LAB"
gate python3 -B "$J/admit.py" "$LAB" "$ARCHIVE"
gate python3 -B Benchmarks/ServiceJoinCases/test_preflight.py
gate python3 -B "$J/test_series.py"
gate python3 -B "$J/series.py" freeze --lab "$LAB"
```

The external review supplies PIN, the SHA256 of manifest.json. Collect only on explicit grant for this pin, a new absolute DEST, an approved external GIVE_LAB_LOCK and matching external GIVE_LAB_HOLD with approved RESERVATION_SHA. This is the only command during that reservation.

```sh
python3 -B "$J/series.py" collect --lab "$LAB" --destination "$DEST" --pin "$PIN" \
  --lock "$GIVE_LAB_LOCK" --hold "$GIVE_LAB_HOLD" --reservation-sha256 "$RESERVATION_SHA"
```

After release and removal of HOLD, seal once. Replay using only the pinned archive, its independently recorded DIGEST, PIN and unchanged source tree. Set GIVE_LAB_HOLD to the approved external reservation path for local replay. A newly computed pin from untrusted records is insufficient.

```sh
gate python3 -B "$J/series.py" seal --pin "$PIN" --destination "$DEST"
guard
python3 -B "$J/series.py" replay --pin "$PIN" --archive "$DEST/evidence.json.gz" \
  --sha256 "$DIGEST" > "$W/replay25.json"
gate cmp "$DEST/summary.json" "$W/replay25.json"
```
