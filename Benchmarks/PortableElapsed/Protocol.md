# Slot 26 · Portable elapsed protocol

This is a separate elapsed follow-up to the [untimed allocation study](../PortableTransfer/Protocol.md). Use its exact stage27 and phase29 packages and .NET 10.0.16 portable execution assemblies. Keep the previous [checks and allocation evidence](../PortableTransfer/Results.md) independent. No compiler, source parsing, JSON response work or setup is inside invocation clocks. This schedule makes no cross-language, process startup, native, tail or portfolio comparison.

## Locked workload

The eight cases are Growth.Newest, Reuse.Run (strict record Fold), Growth.Size and Shared.Newest at 17 and 512 visits each. The first two are primary. Growth.Size already transfers and Shared.Newest must retain shared state on both revisions. Compare each engine only against itself. The checked scheduler shares column handling but has its own Fold path. These two runtime assemblies change together, so exact source-level attribution is limited.

Use the private allocation workspace with its original verified bin-src, bin-phase29, feed, source roots and patch pins. Load the four entry wires directly from the checked archive. Require the original output oracles, work and refusal checks, logs, plan hashes and column eligibility. Use one managed caller and apphost, both byte-identical across revisions. Remove reference symbols before cloning the caller. Only Monad.MapExecution.dll and Monad.Computation.dll change between the two 193-file deployments. Both come from the pinned self-contained JIT runs. Native AOT is excluded. No installation, build or allocation probe is performed by the collector.

On the same Apple M4 Pro use the exact clean child environment in lab.py, one advertised processor and tiering off. No affinity is implied. Admission uses 32 fresh processes. Each verifies CLR version, dynamic compilation, architecture, attached debugger absence, processor count, tiering, expected path, immutable argument and every answer in the same number of invocations as its measured counterpart. Check mode never enters the clock method. The manifest pins host, sources, actual deployment files, controls, input, all 32 outputs and all 384 relative commands. The working directory of each command is the elapsed lab directory. Freeze and verify before a separate exclusive grant.

## Samples and ordering

Each launch deserializes, links, constructs one retained EntryRunner, preboxes its integer and executes one engine. Retain the first invocation (including lazy work) separately. Then take three warm-up batches and nine steady batches. Each batch at 17 visits contains eight checked answers, at 512 one answer. The elapsed window includes invocation, CLR return unboxing and the value check. Keep the raw ticks, Stopwatch frequency and high-resolution status. Only after all batches, record 512 consecutive timestamp differences with zero deltas included. The minimum positive difference is a sampled quantum. It is not a measurement of timer overhead. Report clock-limited observations separately and do not subtract overhead.

The order is fixed by lab.schedule. In each odd block Python Random(3126) shuffles the sixteen cells, starting each pair with stage27. The next even block reverses the entire 32-command order. Six such pairs yield 384 serial fresh launches, 12 paired observations per cell, 3,456 steady batches and 1,152 warm-up batches. Retain every observation in order including errors. Use the designated external HOLD and the single shared nonblocking exclusive lock throughout collection. Verify all pins before and after and check reservation bytes before every launch. Capture two aggregate CPU and load readings at each block boundary. They cannot establish core isolation. On drift, lost reservation, launch failure, invalid ticks or work mismatch stop and preserve the failed row. No removal, retries, pilots or adaptive sampling. Unlock before any offline seal.

## Interpretation

Use the median of nine steady batch means in ns/invocation per process. Divide phase29 by stage27 within a block and report the 12 raw ratios, median, extrema, sorted positions 3 and 10, odd/even medians, sign splits and possible slowdowns (position 10 above 1.10). Show absolute values, sample sizes and both control workloads. Mark a repeated slowdown for investigation when both order strata exceed 1.10.

Apply the [Preview](../Preview/Protocol.md) and [History](../History/README.md) variability rules. Sample standard deviation divided by mean above 10% or range above 25% of median means noisy. Check the nine steady batches, each series of 12 process medians and the 12 paired ratios. Also flag odd/even ratio movement over 10% (absolute deviation of odd/even from one), overlapping process ranges for a paired change above 10%, and median batch durations below ten sampled quanta. Any such reason marks the cell for rerun and excludes it from regression verdicts. Keep the affected data and raw directions visible. Report host interference and adverse control movement in the interpretation. Repeated changes are screens, never formal regression claims without an independent confirmation.

## Private commands

Set W to the absolute private allocation lab, T to this directory, and GIVE_LAB_HOLD and GIVE_LAB_LOCK to the approved external reservation and lock paths. The preparation shell uses the previously verified offline SDK feed. It creates W/elapsed exactly once. To verify an existing lab only run the verify command. No service calls are needed for verify.

```sh
set -eu
guard() { test -d "$(dirname "${GIVE_LAB_HOLD:?}")" && test ! -e "$GIVE_LAB_HOLD" || exit 77; }
gate() { guard; "$@"; }
LAB="$W/elapsed"
gate sh "$T/prepare.sh" "$W"
gate python3 -B "$T/test_series.py"
gate python3 -B "$T/lab.py" freeze "$LAB"
gate python3 -B "$T/lab.py" verify "$LAB"
```

Only after external review and explicit exclusive authorization, supply the approved PIN and RESERVATION_SHA and a fresh absolute DEST. Run exactly one collector and wait for release before sealing.

```sh
python3 -B "$T/series.py" collect --lab "$LAB" --destination "$DEST" --pin "$PIN" \
  --lock "$GIVE_LAB_LOCK" --hold "$GIVE_LAB_HOLD" --reservation-sha256 "$RESERVATION_SHA"
```

After HOLD is removed and sealing authorized, seal once. Use the reviewed archive digest for offline replay from the original sources including the pinned PortableTransfer archive. No executable, shared lock or host inspection is needed during replay.

```sh
gate python3 -B "$T/series.py" seal --destination "$DEST" --pin "$PIN"
guard
python3 -B "$T/series.py" replay --archive "$DEST/evidence.json.gz" --sha256 "$DIGEST" --pin "$PIN" > "$W/replay-elapsed.json"
gate cmp "$DEST/summary.json" "$W/replay-elapsed.json"
```
