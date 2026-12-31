# Reuse without eager evaluation

## Status

Exploring

## Problem

A rate used by two loops might depend only on a tariff. Computing it as soon
as the tariff is available could throw on a rejected request that never uses it.

## Direction and options

Use [the fare examples](../../examples/fares/README.md) to compare recomputation,
first-demand reuse within a call and reuse across an immutable binding. Infer
stability from dependencies. The cost of a longer lifetime includes retained
memory, invalidation and coordinated first demand. Keep a changing host observation
fresh. Never retain a borrowed value past its owner.

## Open questions

May a failed calculation be reused across independent callers? If two callers
simultaneously need the first value and one cancels, who owns the work and budget?
How can an explanation distinguish a cached value from a skipped operation?
Until resolved, do not generalize successful reuse into a shared failure cache.

## Graduation criteria

With tariff `30 / 3`, quantities 2 and 4 yield 20 and 40 with one demanded
division under the same eligible binding. Rebinding `30 / 2` yields 30 at
quantity 2 while the old binding still yields 20. Rejection with a zero divisor
must avoid division. An accepted demand must fail. Compare one worker and more,
source and pins, unstable dependencies and held reads. Report calls, work and
live storage separately. [Loop evidence](../../Experiments/MapExecution/LoopReuse.md)
