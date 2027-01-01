# Slot 08 · CLR provider activation

**Keep this candidate separate from a general rollout.** The isolated activation change helped completed JIT workloads but crossed the slowdown threshold on the same two Native AOT cases. Held service requests allocated less and took longer. Combining this change with other edits needs its own comparison.

[Results and replay](Slot08.md) · [Original protocol](Protocol.md) · [CLR scope](Context.md) · [Raw evidence](slot08.json.gz)

This candidate applies activation.patch alone after seq.patch on the common b100aeb base. Neither the trace07 nor seq3 overlay was applied. The driver, input, baseline binaries and all preflight outcomes match Slot 07 exactly. The candidate's emitted Quoting.dll is byte-identical to the baseline. Both invoke the sequence route. The runtime changed the untraced path to activate a provider within a CLR async method builder and await pending work in a separate settlement helper.

| Cell | JIT change [interval] | Native AOT change [interval] |
| --- | ---: | ---: |
| Gate only, denial | −32.22% [−39.42%, −28.56%] | +7.87% [+6.83%, +8.56%] |
| Three completed calls | −17.94% [−20.00%, −14.41%] | +7.83% [+6.90%, +9.31%] |
| Held lookup | +4.00% [+2.92%, +4.69%] | +1.95% [+1.13%, +3.30%] |

Both order groups agree on direction throughout. JIT denial had the widest paired interval. No timing observations were removed. Both completed AOT slowdowns also appeared in process CPU time. Matched C# moved −1.94% for completed AOT. All other C# control intervals span no change. No controlled comparison identifies a single causal instruction.

For the first two JIT cases, Give used 0.886× and 0.961× the time of matched isolated C#. Against direct C# those ratios were 2.741× and 2.257×. The direct control has weaker callback isolation. Held Give used 1.132× matched C# on JIT and 1.107× on AOT. See the full results for intervals. This reflects a specific CLR interoperability contract. AsyncLocal and SynchronizationContext isolation are host concerns, with no general implication for Give on other hosts.

For a held lookup the candidate's excess allocation over direct C# fell from 216 to 176 managed bytes per request. It still allocated 16 bytes more than matched C#. The raw JIT reduction was exactly 40 bytes per request. AOT reduced the observed total by 39.999573 bytes per request, including 56 extra bytes across a whole measured process also visible on both controls. Completed paths showed no comparable allocation change. No live layout checks were made.

## Bounded validation

In the matching isolated source tree, run the following before preparing the [series](README.md). Supply the pinned local feed. These checks exercise provider context isolation, reentry, restoration, genuine suspension, error identity and known incorrect controls.

~~~sh
DOTNET_PROCESSOR_COUNT=2 dotnet build Experiments/ContextBoundaryChecks -c Release -m:2 -nr:false --source "$FEED" -p:UseSharedCompilation=false -p:NuGetAudit=false
DOTNET_PROCESSOR_COUNT=2 dotnet Experiments/ContextBoundaryChecks/bin/Release/net10.0/ContextBoundaryChecks.dll
~~~

The candidate also passed SequenceChecks and QuoteChecks against its own emitted DLLs. Preflight for the paired run passed all 348 adversarial controls and 36 exact traces. The original schedule, workload size and thresholds are unchanged. Use --variant act08 and --patch "$ACTIVATION" in place of the trace07 name and overlay when preparing this candidate. The raw archive records the whole applied patch chain. No extra timing or layout checks are needed to replay the evidence.
