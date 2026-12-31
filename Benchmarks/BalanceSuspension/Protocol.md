# Balance · suspension protocol for review

Does the untraced provider change reduce elapsed time or managed allocations when both reads start and at least one remains pending? Compare the .36 runtime to .36 plus only async03.patch. The baseline already awaits one pending task directly when its sibling completed successfully. The proposed edit selects smaller untraced provider methods inside Operands. Claim, Capture, the join and the traced provider path remain in place. Interpret observations as changes between these runtime builds. Leave earlier measurements and controls unchanged.

## Cases

Retain the [Slot 25 driver](../ServiceJoinRun/Program.cs), [policy-matched C#](../ServiceBalance/Matched.cs), direct C# and [Balance source](../MatchedMore/Flows.msf). Each pass uses the same 2,048 little-endian integer IDs from 1 through 2,048. Asset returns id + 17. Offset returns 3 × id + 11. Each answer must equal 4 × id + 28. There must be exactly 2,048 starts of each provider, zero denied calls, and 2,048 replies. Both providers must have started and the service result must be incomplete before the caller releases a provider.

| Separate outcome | Asset | Offset | Pending releases per pass | Expected event digest |
|---|---|---|---:|---:|
| asset-held | Incomplete task | Already successful task from the cache | 2,048 | 7929542876634008357 |
| both-held | Incomplete task | A second incomplete task | 4,096 | 11988912484262279973 |

For asset-held, verify the exact cached Offset task reference in the instrumented check. For both-held, use distinct new completion sources, release Asset first, and check Offset and the outer task are still incomplete immediately before releasing Offset. The caller settles each provider inline. Both scenarios exercise real suspension under serial caller control with no injected delays, overlapping requests or network. The second case is a separate outcome with its own admission and summary. Never pool the two.

## Conditions before scheduling

1. From the .36 tar with SHA-256 `6cf12589406f6a65ccae9f6c2400196d772ddcbc7bb2acd7e4c3c3d2bb188295`, verify the clean tree and single runtime patch against plan.py. Produce, inspect and hash both deployed MatchedFlows programs. Require byte-identical services, the same Balance graph and async-independent lowering, two callback sites and one join. Compare the exact original source, API, operation order, inputs, generated C# controls and counter source. Record runtime hashes separately. A change of service or caller requires review.
2. Obtain separate formal clearance on the actual runtime pair, preserving the earlier Dual, independent, lifetime, context-transfer, cancellation, reentrancy and settlement gates. Check both trace modes. Include slot-ordered multi-fault identity, synchronous throws, null task, pre-cancel, matching and foreign cancellation, late cancellation versus failure, reverse and shared-task settlement, isolation of AsyncLocal and synchronization context, trace isolation, and draining after failure. Ambient context is a CLR interoperability concern.
3. Use the [Slot 25 procedures](../ServiceJoinRun/Protocol.md) on a private, offline Apple M4 Pro with the pinned seven packages, .NET 10.0.16 osx-arm64 Release JIT and Native AOT. Keep one advertised processor and disable tiering. Deploy one shared JIT caller with only the runtime DLL changed. Require identical IL inputs for both AOT callers, with any debug-path differences reviewed and both native response files checked. Pin executable, runtime, inputs, counters, host and symbols. Require separate authorization for builds and native linking.
4. Preserve the entire prior cold matrix. Each of the four deployments runs all [120 policy controls](../ServiceBalance/Checks.cs) across both trace settings and all three callers. Match the pinned results, including the direct caller's weaker exceptional and context behavior. Match all six prior scenarios per caller against the independent event oracle with task identity checks and again against the uninstrumented work digest. This gives 18 instrumented and 18 plain cases per deployment in addition to the controls. The measured path uses no callback tracing. Cold event collection by the driver is separate from runtime callback tracing. The four additional cold scenarios receive no measured rows.
5. Freeze all receipts, formal results, caller and production sources, the exact deployment files and schedule in a new manifest. Require a separate exclusive grant on that manifest, the matching external reservation, one nonblocking lock across collection and a fresh destination. Preserve all arguments, stdout, stderr, failures, exits, load and UTC snapshots. Stop at the first discrepancy. No pilots, retries, trimming or substitutions.

## Proposed measurement

Project the exact Slot 25 schedule onto the two cases above. Map stage27 to base36 and join03 to async03 solely for order. Twelve serial blocks each contain two cases × two runtimes × two revisions × three arms. Every even block reverses its predecessor. Both builds use the same arm permutation within a forward cell, cycling the six permutations. Every revision and arm occupies each of six positions twice per case and runtime. Total 288 fresh processes.

Report JIT and AOT separately. Retain the first pass separately, require equality during four warm passes, then retain 16 batches of four passes each. Each batch has 8,192 requests, with one verified digest per pass. Report the median of batch mean ns/request per launch, aggregate serial throughput, process user plus system CPU/request and process-wide managed bytes/request separately. Preserve individual elapsed, empty clock and pending diagnostics. Pending starts after the async service call returns and includes release and completion. Flag zero empty median, any zero reading, or median duration below ten times the empty median. No individual ratios, tail, startup, multicore or offered-load claims.

Within each block compare async03 / base36 separately for Give, matched and direct. Compare Give to both C# arms within each revision. Use matched as the policy control. Keep absolute values, paired byte differences, all 12 ratios, median, minimum, maximum, sorted positions 3 and 10, odd and even medians, sign counts and order splits. Use the [existing screens](../ServiceVariants/compare.py). Flag median at least 1.05 or at most 0.95 with positions 3–10 excluding parity. Flag possible slowdown if position 10 reaches 1.05. Report C# drift and all adverse cases. Suppress CPU ratios if either sample has fewer than 100 total CPU microseconds. Never attribute a byte delta to a specific type from counters alone.

## Offline plan

From the tree root with the designated absent HOLD and a fresh OUT path, generate the order and verify all historical source and oracle pins without starting a service.

```sh
test ! -e "${GIVE_LAB_HOLD:?}" || exit 96
python3 -B Benchmarks/BalanceSuspension/plan.py > "${OUT:?}/balance-plan.json"
```

Add `--trial "$TRIAL" --patch "$PATCH"` to verify the private candidate source and patch against the baseline. This is a proposal. It contains no new deployment, formal clearance or measurement.
