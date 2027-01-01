# Closed Quote read · separate comparison

Use the real [Quote source](../MatchedNext/Service/Quote.msf) with the same 2,048 ascending IDs and two dynamic CLR providers. Only the Lookup contract changes from the historical study. Its value is the total expression unchecked(x * 3 + 1). The pending case now holds authorization. Keep these rows out of the earlier series.

## Artifacts and controls

The original reference uses the fixed seq build of b100aeb. Apply the following overlays in order to a separate extraction of the same base for the opt-in assembly.

| File | SHA-256 |
| --- | --- |
| seq.patch | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 |
| trace07.patch | 6253eccca4c95e51523fe96ae5bf065e05078d96f2f77dd4c55dc0b9b257eda0 |
| closedproviders.patch | 3638dc32ec2f2daa2724ce839f06c0799d7b5bf29d2d5a3e2dd1720f2e342ecf |
| closedseq.patch | ccc5351cec71fbe6108b96585fa77d7ee1659d4cc701a693174624201ea47b5b |

Use the compiler check executable's --emit-quote with a new file, and take Monad.Runtime.dll from the same output. Require Quote slot 3, Lookup, and the previously reviewed revision a989ea8be2d53627a4ac3f937565207552820cebf2a20a5cad1bee38659ded57. The two assemblies define the same type and assembly names. Put seq in its own process and link the other five arms into the companion driver. Use direct typed delegates to the actual published signatures. Retain the original driver files untouched.

| Arm | Method |
| --- | --- |
| seq | Original Quoting.Service.Quote, supplying a pure dynamic Rate task |
| open | Quoting.Service.Quote from the companion DLL, same dynamic Rate |
| bound | Quoting.ServiceBound.Quote, compiled Rate body and two dynamic arguments |
| direct | Ordinary C# with inline Rate and two cooperative awaits |
| matched | Sequential C# with inline Rate, two isolated provider awaits, observed or cancelable fallback through the matched dynamic method |
| dynamic | Matched C# with all three isolated provider awaits and the same pure dynamic Rate task |

A dynamic Rate returns Task.FromResult of the expression, with no counters, tracing, validation or other effects inside the delegate. The direct arm omits provider isolation and normalization. The matched arms preserve the observer, error and cancellation boundaries. AsyncLocal and synchronization context isolation are CLR interoperability concerns. The bound and ordinary Give methods deliberately differ in signature and implementation. No shared adapter should charge a synthetic callback to a closed path.

## Work and acceptance

Denied calls return −1. Ready and held grant once and publish unchecked(12000 / Rate(id) + id), returning the publication argument plus 7. In held, require a pending gate and a pending service result, one authorization and no publication before release, then settle once. Drain each request before advancing. Compare all observable arguments, replies, order, digest and release counts against an independent oracle. The oracle counts potential Rate evaluations from the guard, zero or 2,048. An extra untimed dynamic counting delegate verifies demand. No claim of a measured call count for pure arithmetic. No counted lookup in timed traces.

Require the actual emitted image to pass the compiler probes including stale pin, unsupported provider, rebind, prior observer events and guarded division by zero. Exercise the deployed drivers on both targets with tracing off and on, cancellation, gate and publication failures, null task, pending settlement and changed dynamic providers. Verify original trace slot numbers and ordering on observed fallback. No intentionally hostile callback enters timing.

## Schedule and reporting

Freeze only after the controls. Acquire a dedicated grant and the shared lock. Use Release .NET 10.0.16 on Apple M4 Pro, one logical processor, tiering off. Project the original Slot 04 sequence onto the three Quote cells in each deployment. For odd blocks use the six arm indices in table order permuted by [0, 1, 5, 2, 4, 3], adding the zero-based block-pair index modulo six. Each even block reverses the entire preceding schedule. Thus every arm occupies every position twice, with each ordered neighboring pair twice within cells. Run 12 blocks × 3 cases × 2 deployments × 6 arms = 432 serial fresh processes. Keep load snapshots, every row and any failures. No automatic retries or filtering.

Keep the [previous batch clocks](../ServiceVariants/Protocol.md), one first traversal, four warmups, 16 batches of 8,192 requests, then 2,048 individual and empty durations for clock diagnostics. No individual latency ratios. Use paired process median batch means, process CPU above the 100 μs accounting floor and managed bytes independently. Retain all pairs, ranges, odd and even medians and positions 3 and 10 of the 12 sorted contrasts. Flag a median time change of at least 5% when this exploratory interval excludes one. Report slowdowns and control drift. No pooling, significance or tail claims.

Primary comparison is bound vs open within the same emitted DLL. Compare open vs seq for build drift, bound vs seq for total change, matched vs dynamic for the C# version of closing the read, bound vs matched and direct for residual work and open vs dynamic for open-path overhead. Separate denied, ready and held in both deployments. These contrasts include the ABI and task creation differences and do not identify individual instruction costs.
