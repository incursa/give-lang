# Slot 33 · Suspended Balance operands

**Plan only.** Does separating operand admission from its suspended continuation change elapsed time or managed bytes per request? Compare stage38b with the same tree plus only balance39c. The candidate starts a synchronous activation inside the original CLR context boundary. When Join suspends, the continuation keeps the two claimed tasks, configured awaiter and builder. The source still claims Asset and Offset in order before awaiting. Counters cannot identify an allocating type or establish the safety of context restoration.

[Slot 30 protocol](../BalanceSuspension/Protocol.md) · [Unchanged driver](../ServiceJoinRun/Program.cs) · [Matched C#](../ServiceBalance/Matched.cs) · [Private build plan](Build.md)

## Fixed work and admission

One synchronous caller issues IDs 1 through 2,048 from the same little-endian file. Asset returns id + 17, Offset returns 3 × id + 11 and the reply is 4 × id + 28. Each pass requires 2,048 starts of each provider, zero denials and 2,048 replies. Both providers must start and the outer task must be incomplete before any release. Distinct completion sources settle inline under caller control. Keep the following outcomes separate for JIT and Native AOT.

| Case | Asset | Offset | Releases per pass | Event digest |
|---|---|---|---:|---:|
| asset-held | Pending | Exact cached successful task | 2,048 | 7929542876634008357 |
| both-held | Pending | Distinct pending task | 4,096 | 11988912484262279973 |

In both-held settle Asset first, then require Offset and the outer result still pending. The driver measures serial suspension and completion without external delay, concurrency between requests or network. Matched C# preserves five async boundaries and the policy controls. Direct C# is a separately reported reference with known differences on fault and context paths. No change to the driver, cache, reference callers, cases or counters.

Before admission require the exact managed plan, generated service and provider identities in [Build.md](Build.md). Retain independent evidence for each actual runtime, service, caller IL, native images and order. Bind the formal receipt to the new deployment manifest and both source pins. Include Dual, 1,728 independent context and settlement cases, Quote, lifetime, transfer, shared-task, nested reentry and both explicit ordered restoration cases. Preserve trace on/off, null tasks, synchronous throws, duplicate and multiple failures in slot order, failure identity, pre-cancel, cancellation between admissions, late and foreign cancellation, delayed sibling draining, reverse settlement, tracing isolation, suppressed context and observer restoration. AsyncLocal and synchronization context are CLR interoperability concerns. A historical receipt cannot clear the new pair.

## Cold controls and replay

Only after build authorization and byte checks, freeze the four deployment directories, sources, host, linker inputs, counters, ID file and order before any caller launch. Obtain explicit cold authorization. Run the [37 Slot 30 verbs](../BalanceSuspension/admission30.py) once per deployment in the original order. Preserve exact arguments, stdout, stderr, exit or failure and all file pins. Require .NET 10.0.16, dynamic code compiled only on JIT, one processor, zero exit and empty stderr.

- One controls process validates all 120 policy outcomes across three arms and two trace settings. Compare to the pinned prior result for each runtime, retaining the direct arm's exceptional differences.
- Run check and untraced for direct, matched and Give on cached, fresh, asset-held, asset-held-fresh, offset-held and both-held. Require exact trace, digest, reply order, cached/fresh/release counts, ID digest and corresponding plain work. The cold checks verify cached task reference equality and fresh task nonidentity. Event counts alone cannot distinguish those cases.
- Total 148 cold processes with 480 policy outcomes, 72 event checks and 72 plain checks. Preserve a lossless archive with content-addressed output and canonical payload SHA-256. Recheck each row against the independent [event oracle](../ServiceJoinCases/preflight.py) and pinned reference with admission30.check_one. The four additional cold scenarios have no measured rows.

## Reserved measurement and interpretation

Use the exact 288 Slot 30 coordinates. Replace base36 with base38b and async03 with balance39c at the same positions. Twelve blocks each contain both cases × both engines × both builds × three arms. Each even block reverses its predecessor. Each arm and build occupies each position twice within a case and engine. The 12 contrasts are paired within blocks, with six opposite-order block pairs. No archived timing enters a comparison.

Only after independent approval of the manifest and receipt, take a single nonblocking exclusive lock with the lead's external reservation. Verify the files before and after, check the grant before every launch, capture host load and idle snapshots bracketing every block and UTC per row. Use one fresh destination and one attempt. Stop on the first discrepancy, preserve partial evidence, release the lock and report. No builds, pilots, retries, substitutions, extra repeats or outlier removal.

Preserve first pass separately, four checked warm passes and 16 batches of four passes each. Each launch contributes 131,072 measured requests with identical work. Reuse [Slot 30 observation and comparison rules](../BalanceSuspension/replay30.py). Validate the 23 output lines, 1 GHz elapsed clock, CPU microseconds, every batch and the two separate individual diagnostics. Report median batch mean ns/request, aggregate throughput, process user plus system CPU/request and total managed bytes/request separately. Suppress CPU ratios below 100 total CPU microseconds on either side. Pending starts after the service returns a task and includes caller release plus completion. Flag zero readings, zero median empty clock or durations below ten times its median. No individual latency ratios, startup, tail, offered-load or multicore inference.

For each engine and case show all 12 candidate/base ratios and paired byte differences for Give, matched and direct. Also report Give/direct and Give/matched within each build. Preserve absolute levels, median, range, sorted positions 3 and 10, sign counts, odd/even splits and C# drift. Flag a median ≥1.05 or ≤0.95 when positions 3–10 exclude parity. Surface possible slowdown whenever position 10 reaches 1.05. Report adverse and conflicting results, host interference and order sensitivity before interpretation. Neither subtract control drift nor infer a timing win from an allocation reduction.

After release seal the exact cold and measurement archives independently. Binary-free replay must verify the manifest, receipts, schedule, reservation, all 288 ordered rows, 24 snapshots, completion marker and input hashes, and recompute all comparisons from raw counters. Require negative tests for changed roles, provider identity, headers, failures, incomplete rows, counter corruption and order drift. Preserve prior artifacts and never require future production sources to equal stage38b for archived replay.
