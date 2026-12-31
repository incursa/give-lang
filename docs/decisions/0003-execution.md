# ADR 0003. Preserve demand, completion and permission across calls

**Accepted.** [Origin and alternatives](../design/001-architecture.md)

## Decision

Functions give the programmer a name for a computation. Give can look through a
call or use a verified dependency summary. Neither inlining nor retaining a helper
may add a whole-call barrier, skip required completion or duplicate an observation.

| Question | What the model must preserve |
| --- | --- |
| Is the operation selected? | Guards and branch polarity. Dormant code still type-checks. |
| Is the result needed? | Requested outputs, projections and separate mandatory work |
| Is it ready? | Its own inputs and required validation, independent of unrelated outputs |
| May work begin? | Successful predecessors, serial boundaries, resource order, ownership and host admission |
| What must finish? | Required children, complete outputs at publication, cancellation and cleanup |
| What did an observer see? | Values, classified faults in defined order, attempted operations and acknowledged effects |

Counterexample from the original ordering review. A failed check precedes a
helper that simply returns an already available argument. A later write of that
result must stay blocked. Forwarding the value without its permission was wrong
even though two implementations originally agreed. Forcing every result at every
call would fix that example by losing independent readiness.

A named binding shares one computation. Two fresh provider expressions may see
different answers, even with identical arguments. Pure reuse must preserve demand,
guards, failures, recovery and observable budgets. An empty traversal must not
force an otherwise unused division.

## Ordering

Keep settlement of conflicting accesses distinct from a requirement that an
earlier statement succeed. A `serial` statement boundary can require completion
that an ordinary projection skips. Independent operations within one statement
can still overlap. Moving a calculation into a separate serial statement can
change the output prefix before a fault. Preserve the declared version's rule.

Cancellation stops new work as the contract permits and drains owned work or
transfers responsibility explicitly. A canceled caller cannot infer that a
dispatched write did not commit. Preserve acknowledged writes and report
uncertainty. Ordering provides neither rollback nor cross-process isolation.

## Consequences

First avoid unnecessary work, then share stable work, then overlap independent
work. Prove eligibility before considering elapsed time. Distinguish waiting on
I/O from concurrent CPU execution. The same program must have a correct one-worker
execution. Keep failure selection independent of reply speed.

[Execution requirements](../specs/execution.md) · [Serial versions](../../Experiments/LanguageChecks/Modules.md#serial-call-compatibility) · [Ordering controls](../../Experiments/SpecAttest/README.md) · [Observed order](../../Experiments/WorkerChecks/Dispatch.md) · [Serial output example](../../GIVE_ROADMAP.md#when-a-serial-write-can-precede-a-fault)
