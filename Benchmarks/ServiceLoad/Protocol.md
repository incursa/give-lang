# Open-loop Balance study

**Requires a separate grant.** The question is whether Give p95 scheduled-arrival-to-reply latency stays within 1.20× isolated C# at equal offered load and error rate, separately for JIT and Native AOT. Use this one service as a finite stress case. Keep sequential microbenchmarks, production SLOs and portfolio scores separate.

## Freeze before eligibility or deployment

Pin the approved integrated release, its actual Flows project, shared emitted MatchedFlows.dll and Monad.Runtime.dll, assembler inputs, generated direct and matched references, clock, exact schedule, oracle, self-contained drivers and environment. Use the same Apple Silicon host, Release SDK 10.0.302, .NET 10.0.16 osx-arm64, one advertised processor, tiering off and the same CLR controls as [Balance](../ServiceBalance/Protocol.md). Require the signed-off independent-admissions route and prior failure, context, cancellation, sibling settlement and reentry checks on those exact binaries. Use the real typed export and the existing ServiceBalance Matched.cs, Direct.cs and ControlTrace.cs unchanged. Direct is a lower-work reference. Isolated matched C# alone is the p95 comparator.

## One bounded arrival trace

Schedule 1,024 bursts of 16 simultaneous requests one millisecond apart, 16,384 total and 16,000 offered requests/s. Queue every request at its original absolute offset. A stalled host owes every intervening arrival. Admit FIFO up to eight in flight. No waiting for a prior batch before the next scheduled burst. Never drop, resample, slide timestamps, sample only on completion or stop at a clock deadline. Drain after the 1.024 s arrival window. Preserve a timed-out or failed process separately as an invalid study, never trim slow rows or quietly replace a block.

Use the same 2,048 ascending account IDs eight times. For zero-based request k, fault Asset when k modulo 128 equals (17 × floor(k/128) + 13) modulo 128. This rotates through all burst positions with 128 errors (0.78125%). Fault by returning a failed task or failing the held task, never by a synchronous throw. Require that identical exception object to reach the consumer, plus both provider attempts in order. Return cached Asset(account) = account + 17 and Offset(account) = 3 × account + 11 for successful inputs. Expect 4 × account + 28 on success. Offset always completes inline. The completed case may have only one in flight. In the held case install a fresh pending Asset task, validate the second provider and pending service before release, then complete Asset no earlier than 200 µs after issue. Verify real overlap, exact ID and call counts and all replies or errors. The provider delay is local and controlled.

Use a single dispatcher with due releases first and FIFO admissions. Provider release time depends on actual issue time. Scheduled arrivals never depend on dispatcher progress. Wait until the next arrival or release with Darwin nanosleep, record release lateness, and capture completion at result or error consumption using a preinstalled per-request continuation. Include callback and continuation scheduling costs, even during queue buildup. No timestamp projection from an assumed service cost. Preallocate immutable inputs, telemetry, delegates and task cache outside the measured window. Include per-request pending tasks and faults inside it. Warm 128 bursts including failures and exercise pacing before recording a fresh trace. No active trace observer during measurement.

## Decisions and diagnostics

Use the nearest-rank p50/p95/p99 and maximum over **every** scheduled request, including expected failures. Primary duration starts at scheduled arrival and includes dispatch delay, capacity waits and service. Also report start-to-consumption service time, queue delay, success and error subsets and held release lateness separately. Report scheduled and achieved rates, success throughput including drain, CPU per offered request (process user and kernel), total managed bytes per request, peak outstanding and queued counts, window misses and drain. Mark a run with outstanding requests at the window end, any admission delay ≥1 ms or any release lateness ≥1 ms. A missed window is a saturation warning and remains in the data. Show all runs and warnings. Compare successful throughput and error count at the same demand. Report failures and timeouts explicitly.

Run 12 blocks × two cases × JIT/AOT × three arms = 144 fresh processes serially on a future exclusive grant. Shuffle the four cells on each odd block with fixed seed 3124. Visit the next permutation of direct, matched and Give in the cell, then reverse the whole preceding block on each even block. Retain per-request data, first/last UTC and order, host snapshots and all failures, independently replay the traces and pin the raw data. Report within-block ratios of per-process p95, p99 and separate time, CPU, throughput and bytes. Show all 12 ratios, median, positions 3 and 10, min/max, arm order and odd/even groups. Compare p95 against 1.20, explicitly identify threshold-straddling or order-sensitive cases and flag overload before interpreting parity. Do not pool bursts as independent samples. Even 1,024 bursts share queues, runtime state and one process. Tails are descriptive for this trace and replication across fresh processes is required. This single workload cannot certify a general service target.

A deterministic burst is not a production arrival model. Sleep precision, runtime scheduling and the 200 µs common delay can dominate the measured tail or mask a real difference in service overhead. A common delay never justifies skipping the queue and service breakdown. Service durations here include contention. A different arrival rate, capacity, fault mix, cross-thread continuation policy or external generator requires a separately declared study. Estimated host reservation 4–6 minutes including startup, warmups, snapshots and drain, subject to functional preflight. No pilot or adaptive selection of a favorable rate.

## Independent replay and checks

Run `python3 -B Benchmarks/ServiceLoad/test_oracle.py` for offline fabricated traces, including a 2.5 ms schedule stall. The offered count stays fixed, service duration is unchanged, and the queue delay must raise observed p95 by the entire stall. These values are unit-test inputs. No deployment or timing is implied.

The project takes Lab from the approved integrated final Balance workspace. Its caller selects the three preexisting methods by typed delegate. Preflight must inspect linked artifacts, verify generated references and run the pending, failure and sibling controls on the exact deployed host. The collector requires explicit absolute GIVE_LAB_HOLD and GIVE_LAB_LOCK matching approved arguments resolved outside the archive, acquires the host-wide exclusive lock before any measurement, verifies both manifest endpoints, and retains partial output on failure. The child checks supplied path identity and file presence. It cannot prove that the parent owns a reservation. Never launch it separately.

Each process emits the runtime, dynamic-code flag, advertised processor count, mode and arm. The next line holds Stopwatch frequency, process user and kernel CPU microseconds, and managed bytes. Every subsequent row is in ordinal order. The fields are ordinal, account, admission, Asset issue, Offset issue, return of exported task, release (−1 on completion), result consumption, observed provider order 12 and reply (−1 only for the designated checked failure). All times are integer offsets from the same process origin. Derive nominal arrival by integer division of burst number × frequency by 1,000. Release eligibility uses ceiling division of frequency by 5,000. Durations include error handling. Use oracle.inspect on each complete row set and oracle.paired on all validated keyed summaries. Emit the control and overload diagnostics even if an interval appears favorable.

Use a separate clean output path with the seven pinned packages in feed. Supply absolute paths. LAB is the integrated final ordinary build root containing extra/lib, balance/Direct.cs and balance/ControlTrace.cs. Reference the trusted integrated manifest and SHA-256. Use the original private build environment and set GIVE_LAB_HOLD and GIVE_LAB_LOCK explicitly to the external reservation paths. The build and verification steps require the absence of HOLD. The check runs 120 cases per deployment plus six untraced 16,384-request traversals per deployment. Those use a logical clock, real emitted service and task completions, and the same FIFO scheduler with a deliberate 2.5 ms dispatcher stall at burst 17. The logical runs produce no elapsed time, CPU or allocated-byte estimates. Their marker prevents accidental admission to the timing analysis.

~~~sh
dir=Benchmarks/ServiceLoad
sh "$dir/build.sh" "$LAB" "$OUT"
python3 -B "$dir/test_oracle.py"
inputs=(--lab "$LAB" --out "$OUT" --integrated "$INTEGRATED" --reference "$INTEGRATED_SHA" --pins "$PINS")
python3 -B "$dir/campaign.py" "${inputs[@]}"
~~~

Only on a separate explicit grant, after verifying the printed digest and reviewing the linked inputs and controls, add these arguments. Use a new empty destination name. The loop checks every launch against the oracle, saves each complete raw stdout and stderr immediately, samples host load around each block and releases the reservation before archiving. If interrupted keep all partial records. Do not resume or substitute samples.

~~~sh
python3 -B "$dir/campaign.py" "${inputs[@]}" --approved-output "$DEST" \
    --manifest-sha256 "$PIN_SHA" --lock "$GIVE_LAB_LOCK" --hold "$GIVE_LAB_HOLD"
~~~

Replay is offline. The gzip JSON Lines stream starts with a manifest and host snapshots, followed by 144 launch rows. The driver reports a settlement when the consumer has read the result or verified the failure. Allocations include host work during dispatch and settlement, and exclude preallocated trace arrays, delegates, task cache and result serialization. CPU includes dispatch and process activity during the run. Neither is a duration. Scheduled rate is fixed. Achieved throughput uses the greater of the arrival window and last observed settlement. The window rate explicitly excludes late completions. The number queued includes equal-time arrivals just before admission. The concurrency diagnostic uses observed start and settlement intervals. A tie at timer resolution can reduce that count. On the overload screen retain the full distribution and report any missed window or late admission alongside the ratios.

~~~sh
python3 -B "$dir/evidence.py" "$DEST/load.jsonl.gz" "$RAW_SHA" "$PIN_SHA"
~~~
