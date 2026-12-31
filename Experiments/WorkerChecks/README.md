# Count workers and pending reads

For one ordinary entry that combines stock, supplier waits, packing loops and ordered writes, start with [two cuts and one ledger](Dispatch.md).

Can the desk do useful work while two supplier quotes are outstanding?
Run this from the development checkout with the .NET 10 SDK.

```sh
dotnet run -c Release --project Experiments/WorkerChecks
```

This compiles the [two-bin order](../../examples/collections/inventory/bins/supply/order/Order.gv)
and [shelf total](Shelf.gv) as separate applications over the same
[stock library](../../examples/collections/inventory/bins/frozen/Stock.gv).
Only the order gets a supplier binding. The check uses in-memory offers
and a simulated printer. It needs no server, devices or editor.
The first section [shares a limit across producers](#share-a-limit-across-producers).
Then the map comparison below runs independently. Look for
`PASS worker and provider checks` after both checked and prepared runs.

## Read the two counters

```text
Two independent rows, map limit 1 including caller
2 pending reads during map: peak 1 (caller + 0 extra), finished [0,1], totals [2794,6858]
Two independent rows, map limit 2 including caller
2 pending reads during map: peak 2 (caller + 1 extra), finished [1,0], totals [2794,6858]
```

The desk checks bins 2 and 8. Both are missing. The supplier returns two
incomplete tasks. [The host](Requests.cs) checks the request log for both
pending reads, then calls a synchronous map on the same thread before it
releases either reply. A suspended read has no worker waiting inside it.

The map has **two independent inputs**. Row 0 totals bins 1–3, or
`(0 + 2 + 9) × 254 = 2794`. Row 1 totals bins 7–9, or
`(13 + 2 + 12) × 254 = 6858`. The pure lookup uses two inches for a
missing bin. Each row gets its own runner. The host explicitly submits
these rows together. The compiler doesn't automatically split the loop.

**Peak** counts open Give loop evaluations. [The check](Workers.cs)
observes the second visit inside each evaluator, after the first bin.
With one worker both rows run on the caller. With two, each row must
reach that visit on a different managed thread before either can pass.
Row 0 then waits for row 1 to finish. The output array retains input order.
The gates establish overlapping evaluations, even on a machine that
time-slices the threads. They measure neither processor utilization nor
speedup. Timeouts only guard against a stalled test.

Then the host settles the second supplier before the first. Offers of
five and three inches give `2032`. These scripted answers differ from the
[fixed supplier table](../../examples/collections/inventory/bins/supply/Desk.gv.reads.json).
Rows are numbered from zero and supplier occurrences from one.

## Change one constraint at a time

| Control | What the check observes |
| --- | --- |
| Ordinary order, pending limit 1 | The second supplier starts after the first settles. |
| `serial` main, pending limit 2 | Statement order still permits only one outstanding quote here. |
| Bin 1, then 8 | A stored zero skips the first read. Only bin 8 needs an offer. |
| Bin 8 twice | The same argument produces two fresh observations, five and three. |
| Both suppliers fail | Bin 8 fails first. The order surfaces the original bin 2 exception. |
| Two orders, pending limit 1 each | Both admit one read. Canceling one stops its next admission while its peer finishes. The canceled caller waits for cleanup. |
| Two faulty shelves | Bin 1000 fails its contract before bin 12 overflows in row 0. The lowest failing row wins. One worker stops at row 0. |
| Cancel at visit 2 | Admitted loops close, a third row stays unstarted and no partial results escape. The next map in the same budget reaches its original peak. |
| Cancel while reading the item count | Even an empty map reports the original cancellation token. No item is read. |
| Dispose a previous CPU limit twice | The active one-worker scope still reports `one-worker` for both operands. The check does not depend on the measured cost of either operand. |
| [Ordered printer](Printer.gv) | Two links share one receiver. Canceling queued ticket 2 skips its callback. Canceling active ticket 1 holds the receiver through cleanup. Ticket 3 succeeds in both cases. |

## Where the limits apply

- [AsyncEntryRunner](../MapExecution/AsyncEntryRunner.cs) limits outstanding
  provider work **per request**. Ordered access additionally depends on
  the shared [effect domain](../MapExecution/EffectDomain.cs).
- [CollectionExecution.Map](../Runtime/CollectionExecution.cs) counts the
  calling thread in its per-map worker limit.
  [CpuExecution.Limit](../Runtime/CpuExecution.cs) shares up to
  `workers - 1` spare helpers in the flowing execution context. A separate
  control starts **two external callers** under one `Limit(1)`. Each asks
  for two workers and runs inline. Both callers reach the gate, with zero
  helpers. A host that needs a total ceiling must also bound caller
  admission. Waiting for both rows inside a production map could deadlock
  when no helper is available. Only the controlled test uses those gates.
- [Ordered streams](../Runtime/OrderedStream.cs) have their own per-run
  worker, window and byte limits. This example exercises the map and
  request APIs. It makes no stream throughput or backpressure claim.
- The [fare binding](../../examples/fares/README.md) has a separate
  lifetime. Keep each mutable binding with one owner. No cache or
  binding is shared between these map callbacks.

## Share a limit across producers

Suppose two desks can send work to the same shelf calculator. Giving each
one a local worker limit still lets both callers compute. To cap their
**combined** work, give both desks the same [EntryLanes](EntryLanes.cs)
object. Run just this experiment from the checkout root.

```sh
dotnet run -c Release --project Experiments/WorkerChecks -- --admission
```

Look for these lines in both checked and prepared mode.

```text
2 pending reads during scope: 1 active, 2 queued, next Full, unexpected visits 0, FIFO [Overflow,6858], quota then 2794
2 pending reads during scope: 2 active, 2 queued, next Full, unexpected visits 0, FIFO [Overflow,6858], quota then 2794
```

[The exercise](AdmissionChecks.cs) holds the supplier replies open while
the shelf calculations enter their second iteration. It counts distinct
threads inside those evaluations. A second producer can still submit work.
With all lanes reserved and two jobs waiting, another offer gets `Full`.

Canceling a queued job frees its place immediately. Canceling a running job
keeps its lane reserved through the loop's cleanup. During that cleanup the
queue is full again and another offer still gets `Full`. The refused jobs
and withdrawn job record zero loop events. When the lane becomes available,
it takes the two waiting jobs in order. The first overflows at bin 12.
The second totals 6858 despite a later edit to its producer's input array.
A separate one-visit quota stops a three-bin calculation. The next submission
succeeds with 2794. Only then do the two supplier replies settle, second first,
and the order returns 2032.

### Submit one job

This is a host experiment within WorkerChecks. It adds no language syntax
or runtime-wide policy. Given the verified `shelf` link from [Program.cs](Program.cs)
and a caller cancellation token, a C# host can use the same internal class.

```csharp
// The host owns this scope. Share it across producers until shutdown.
await using var scope = new WorkerChecks.EntryLanes(shelf, workers: 2, capacity: 2);

// Each producer submits once. Never wait for capacity on a lane.
var status = scope.TrySubmit([7, 3], out var reply, token,
    new Monad.MapExecution.IterationOptions(maxIterations: 64));
if (reply is null)
    Console.WriteLine(status);
else
    Console.WriteLine(await reply); // 6858 on success
```

| Status | Meaning at admission |
| --- | --- |
| `Assigned` | A lane is reserved. Its evaluation can start later. |
| `Queued` | A waiting slot is reserved. The next available lane takes the oldest waiting job. Completion order can differ. |
| `Full` | No capacity. The producer decides whether to drop the offer or pause its own bounded input. |
| `Canceled`, `Closed`, `Nested` | Already canceled, shutdown started, or submitted from inside a lane. |

Only the first two statuses supply a task. Submission briefly locks queue
state and never waits for a slot. There is no retry or list of blocked
producers. Accepted integer arguments are copied before submission returns.
An accepted job can subsequently fail or be canceled. At settlement a
requested caller stop takes priority, followed by scope shutdown, then
the evaluation's own failure or result. An already published result stands.
Disposal closes admission, cancels queued and active work and joins the lanes.
Cancellation is cooperative. A stuck host observer could prevent shutdown.

### What is bounded

- Each scope accepts one revalidated, closed pure entry with up to 64
  `int` inputs and an `int` result. Provider bindings and separate scalar
  compositions are refused. A wrong argument count throws before admission.
- A scope has 1–64 lanes and 0–4096 waiting slots. One runner belongs to
  each lane. Idle lanes await an assignment without holding a thread.
  The caller only submits. Each lane uses `CpuExecution.Limit(1)`, so a
  nested collection map has no spare helper. Recursive lane submission and
  joining a scope from its own evaluation are refused. Keep instrumentation
  synchronous and free of detached work.
- The bound applies to admitted jobs. Producers, their input storage,
  completed replies retained by consumers, other scopes, outstanding
  supplier reads and ordered receivers have separate lifetimes and limits.
  A job count alone cannot bound total bytes, compute cost or latency.
- [The race checks](LaneChecks.cs) contend for one lane with no queue, race
  cancellation against promotion eight times per execution mode, and stop
  scopes with active and queued work. They check that cleanup completes,
  no job runs twice and capacity returns. These finite checks establish
  neither fairness among producers nor throughput.

## Fare batches on the same queue

[Run independent rider batches](../../examples/fares/README.md#run-independent-rider-batches)
with `dotnet run -c Release --project Experiments/WorkerChecks -- --riders`.
The shelf and fare adapters use one [queue implementation](WorkLanes.cs).
Each run creates its own host scope. No queue or binding is global.

[The fare adapter](FareLanes.cs) admits a value snapshot of a tariff and
1–64 trips. The exercise allows two waiting batches and one or two active
batches. The lane creates a new [scalar binding](../MapExecution/ScalarRunner.Binding.cs)
only after assignment. It calls and inspects that binding serially. Only
detached per-trip answers and operation counts leave the batch. This uses
the existing checked binding rules, with no changes to ordinary Give calls.

[The checks](RiderChecks.cs) compare each trip with an ordinary checked
trace and hand-written expectations. They keep both lanes occupied at a
known call boundary in the two-lane run, then let one lane process the
remaining batches. The peak counts open batches, including a paused
owner. A full submission and a queued cancellation each create zero
bindings. In a separate control, canceling after a successful second trip
discards the partial batch. Resubmission computes its own first rate.
Cancellation is observed between scalar calls and at publication. A
single scalar calculation cannot be interrupted by this adapter.

This is a finite batch exercise. It doesn't schedule an endless stream,
interleave requests within a binding or measure the cost of dispatch.
