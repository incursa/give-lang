# ADR 0005. Choose execution strategy inside the selected target

**Accepted direction.** Automatic placement is implemented for experimental subsets.
[Origin](../design/001-architecture.md) · [Outstanding integration work](../design/004-hardware-placement.md)

## Decision

Keep two independent choices. The developer picks the artifact. Give chooses
eligible implementations within its declared execution environment. A portable
program does not encode device names, last run timings or measured thresholds.

1. Establish what is demanded, what is shared and which order is mandatory.
2. Prove a region safe for the proposed transformation. Include aliasing, guards,
   index equivalence, read and write sets, checked intermediates, reduction laws,
   budgets, cancellation and any exact observation required by the caller.
3. Select among eligible paths. Consider scalar cost, worker availability, instruction
   set, transfer, launch, resident inputs, synchronization and result handling.
4. Verify completion and publish once. Expose the reason for the choice.

**CPU.** Use scalar operations, vector instructions, fused loops or bounded CPU
workers as appropriate. For Native AOT the declared deployment architecture and
CPU feature baseline govern legal instructions. Never infer them from the build
machine. Guard optional specializations at runtime with a correct portable path,
or explicitly require the feature in the deployment contract. Retain a scalar tail.
CIL may rely on JIT support. Wasm features require a compatible module and host.

**CPU and GPU.** The scheduler may split independent regions or proved partitions,
overlap ready CPU work with device work, or keep intermediate values resident.
Pure, repeatable work over stable inputs is eligible for device recovery. No device
path may own an ordered side effect. Keep task dependencies and original output
order. A small workload may be best left entirely on CPU.

**Failure.** In automatic mode drain a failed submission. Retain only independent,
verified complete partitions. Discard partial results and run missing pure work
once on CPU within the original budget. For an indivisible result the whole region
is missing. Do not retry a Give failure, cancellation, invalid result, disagreement,
exhausted budget, effect or published work. Explicit device tests must report
unavailability. A broken output stream must never trigger another publication.

## Reason and evidence

A uniform target does not imply uniform hardware. Machine observations can improve
placement, but cannot authorize a transformation or change the selected artifact.
Keep one CPU baseline per host with optional accelerator capabilities. A separate
host and device binary for every possible pair would complicate distribution.

CPU feature catalog (`Experiments/Library/CpuCatalog.cs`) · Population count (`Experiments/Library/PopCountLowering.cs`) · Grouped analysis (`Experiments/Computation/GroupedRows.cs`) · Experimental placement (`Experiments/MetalHost/Loops.md`) · [Execution tests](../specs/execution.md#hardware-and-recovery)
