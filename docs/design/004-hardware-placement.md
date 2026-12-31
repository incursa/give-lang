# Dynamic CPU and GPU placement

## Status

Exploring

## Problem

The [placement policy](../decisions/0005-placement.md) is settled. How far can
the product safely apply it? A small conversion can finish on CPU before a
device submission would start. A long chain can profit from keeping data on
the device. Independent fields of the same request may favor different devices.

## Options and trade-offs

| Strategy | Evidence to collect | Cost or risk |
| --- | --- | --- |
| Scalar, intrinsic or SIMD CPU path | Enabled and disabled features, tails, allocation and code size | Added variants, deployment compatibility |
| Split independent graph regions | Readiness, overlap, dependencies, bytes crossing devices | Launch, transfer and synchronization |
| Split a single input into partitions | Proven bounds, independent writes, safe merge and exact publication order | Skew, extra storage, checked overflow |
| Fuse or keep values resident | Barriers removed, live buffers and output parity | Extended lifetime, hidden failures |
| Adapt from measurements | Cold and warm costs, changed size, persistent losses, missing device | Wrong estimates, excessive probing |

Prefer the least costly proven path. Profile history may guide legal choices.
A machine-specific estimate cannot become a property of a saved model.
For a concrete example, two independent image fields can start on different
devices while their consumer waits for both. That does not establish that
every loop can be divided into arbitrary chunks.

## Open questions

How do host cancellation, the remaining visit budget, exact trace mode and
device staging interact? Which kernels ship as optional assets? What happens
on a host without the expected device or vector instruction? How should a
runtime bound failed probes without missing a changed workload?

## Graduation criteria

Run [hardware and recovery checks](../specs/execution.md#hardware-and-recovery)
on the byte graph (`Experiments/MetalHost/Loops.md`)
and typed grouping (`Experiments/MetalHost/Grouped.md`). Include dependency
and overflow cases that must refuse splitting. Compare the same approved plan
on each path. Report cost before enabling an optimization by default.
