# Checking suspended provider calls

Run `dotnet run --project Experiments/SuspensionChecks -c Release` from the
repository root with .NET 10. These checks have no compiler dependency.
They exercise the [retained async contract](../DeveloperPreview/Async.md)
directly with checked computation models and providers controlled by the test.

[Cases.cs](Cases.cs) pairs each hand-written graph with an independently
specified list of demands. For example, `["BA", "W"]` means both reads
are needed, B has priority if both fail, and W depends on the success
of both. `["BAW"]` also needs W, but the graph gives it no dependency on
the reads. The expected demands and failure are calculated without calling
the runner. A method parameter can be unused, used twice, or used in a
different order from the caller's local bindings.

[Program.cs](Program.cs) enumerates failures, immediate and suspended
answers and release permutations for those small graphs. It checks the
synchronous reference, both async entry paths, cancellation and drainage.
[Receiver.cs](Receiver.cs) separately checks conflicting users of one
receiver. [StopChecks.cs](StopChecks.cs) covers cancellation callbacks
that throw or synchronously complete an outstanding provider. The caller
must still observe the original stop reason. Timeouts are hang guards.

The original corpus has 18 fixed models, 202 synchronous controls, 2,370 ordinary
async schedules, 5,322 cancellation schedules and 624 contending pairs.
These finite cases cannot cover every graph or every thread interleaving.
[Entry checks](../EntryChecks/) exercise additional record completion, loops,
quotas and observation. [Fulfillment](../Fulfillment/README.md) and
[Give.Http](../TypesBcl/Http/README.md) exercise compiled source and
provider lifetimes.

## Nested results

`NestedSchedules.cs` adds a child record with two reads, a second projection
of the same child, a prerequisite and an independent ordered audit. A
whole-result request needs both fields. Projecting the second field skips
the first, and the repeated reference shares one operation. Expected
failures follow the named obligations in the model, independently of
provider release order.

The additional matrix covers 20 synchronous controls, 20 ready cases, 60
held schedules, eight mixed cases, eight cancellations, four guarded
variants and two receiver contention cases. The [shipping comparison](../ShippingQuote/README.md#nested-records)
uses Give source, a separately authored model and a Python calculation to
check the same distinction through real callers.

## Reusing a runner

[ReuseSchedules.cs](ReuseSchedules.cs) runs two concurrent requests on
one runner with a shared receiver. Each request reads a price and then
tries to save it. In the queued case, canceling the waiting request must
leave its save provider untouched. A third call on the same runner must
receive its own receipt. In the active case, a reply can arrive before
the provider finishes cleanup. The receiver must remain occupied until
that cleanup ends, including when the provider faults.

The 16 schedules cover checked and prepared execution, each request in
the leading position and four outcomes. These are withdrawal while
queued, cancellation with a late value, cancellation with a late fault
and an uncanceled late fault. The checks distinguish an external stop
from a provider exception and compare callback counts and receipts.
Receiver admission alone cannot establish whether a write persisted.
