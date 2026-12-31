# Ordering operations on shared state

A cursor pair has two independent positions. Moving the left cursor can overlap moving the right cursor. Reading a consistent pair requires both positions to stay fixed for the duration of the read. In the [sample program](../ResourcePilot/Rules/Cursors.msf), the two labels supplied to `Snapshot` carry no information about the moves. The provider's access contract supplies that missing dependency.

```text
AdvanceLeft(dx)  ── left  ──┐
                            ├── Snapshot(leftLabel, rightLabel)
AdvanceRight(dy) ── right ──┘
```

The [manifest](../ResourcePilot/Rules/Cursors.msproj.json) assigns the symbolic receiver `pair` to all three operations. `AdvanceLeft` claims group `left`, `AdvanceRight` claims `right` and `Snapshot` claims both. Each claim is exclusive, including an observation. Two snapshots conflict even if neither mutates either cursor.

## What is ordered

| Construct | What the program owes |
| --- | --- |
| Deferred value or ordinary `read` | Compute it when demanded. A discarded lookup may never start. A read that consumes input or advances a cursor cannot use this promise. |
| `serial` | Require previous siblings in the scope to succeed or be skipped before subsequent siblings proceed, even on unrelated resources. This gives order within one invocation. |
| Ungrouped `ordered` | Preserve the sequence on one resource within the invocation. A prompt and its corresponding input read can share the [terminal](../Dialogue/Rules/Dialogue.msproj.json) even though one produces no argument for the other. |
| Grouped `ordered` | Preserve source order of conflicting claims within an invocation. Also exclude overlapping calls from other invocations using the same provider scope and intersecting groups. Disjoint claims may proceed together. |

Ordered calls are observable even when their results are unused. A branch that excludes a call still excludes its effects. A skipped middle call cannot let the next conflicting call overtake a required earlier one. A failed required predecessor prevents its successor from running. A separate invocation does not inherit the previous invocation's failure just because it uses the same state.

## What the host owns

The [provider](../ResourcePilot/CursorPair.cs) owns one [ResourceScope](../Runtime/ResourceScope.cs) per actual pair. It binds each callback to its full claim set.

```csharp
private readonly ResourceScope scope = new();

public ResourceMethod<Func<int, CancellationToken, Task<int>>> AdvanceLeft =>
    scope.Bind<int, int>(["left"], AdvanceLeftAsync);
```

The host passes the bound methods to the generated export. Every method for the same symbolic receiver must use the same scope within a call. Distinct receiver names in the same invocation must resolve to distinct scopes. Group membership must match the declared set exactly. A provider may list the same groups in another order. Fresh bindings are fine when they reuse the right scope.

Two actual cursor pairs with separate scopes can each advance their own left cursor. Two wrappers around one pair must share its scope. Allocating a fresh scope per call or exposing an unguarded field lets callers bypass exclusion. The compiler cannot discover physical aliases by comparing object contents. All access paths, including direct C# callers, must cooperate.

When multiple invocations contend, the scope arbitrates requests in queue order for conflicting claims. This does not specify which concurrent caller reaches the queue first. A queued request for both groups prevents later conflicting requests from passing while it waits. A third independent group can still run. Keep the scope for the lifetime of the protected state, including through outstanding asynchronous cleanup.

## Where atomicity ends

* **Method admission.** The scope reserves every requested group together. A waiting operation holds no partial claim. The provider runs outside the queue lock. Claims remain reserved across awaits until its returned task settles, including on failure or cancellation. A cancellation request alone cannot free a running provider's claims.
* **Compound changes.** A protected increment can safely read, compute, await and write under one claim when every access cooperates. Issuing separate protected `Read` and `Set` calls permits a competing invocation between them, even inside a serial function. Implement an indivisible transfer or a two-cursor update as one provider method claiming both groups. Failure after a mutation does not undo it. Rollback and durable commits still belong to the storage protocol.
* **Observation.** A snapshot excludes concurrent participants while it runs. Another invocation can move a cursor between `AdvanceBoth`'s individual moves and the snapshot. A caller that needs the exact state produced by its own pair of changes should use one method that changes both positions and returns that state.
* **Visibility.** A volatile field can constrain a single access's memory ordering. It cannot make a read followed by a write into one atomic increment or guarantee a coherent pair of reads. For one independent counter an interlocked operation may suffice. For a synchronous invariant a private lock can be appropriate. The scope supports asynchronous operations that suspend without holding a thread-bound lock.
* **Reentry.** Keep the protected body inside one provider task. Nested entry on the same active scope is rejected. Avoid cycles across separate scopes and never detach work that keeps touching a group after the task completes. This is an in-process agreement, with no distributed locking or recovery guarantee.

## Inspect the machine contract

Run these from the checkout root with .NET 10. The first command prints the plan. The second runs the generated C# caller. The third uses Python and the Library CLI in an isolated build directory.

```sh
dotnet run -c Release --project Experiments/Library -- plan Experiments/ResourcePilot/Rules/Cursors.msproj.json
dotnet run -c Release --project Experiments/ResourcePilot
python3 Experiments/ResourceContract/check.py
```

A root manifest may add `groups` to an `ordered` import that names a `resource`. Supply 1–16 distinct identifiers, each 1–200 ASCII characters matching `[A-Za-z_][A-Za-z0-9_]*`. Names are case-sensitive. Omit the property for the legacy contract. Empty or null lists, groups on pure or read imports, and mixing grouped and ungrouped declarations on one receiver are invalid. The root owns all callback declarations, including contracts used inside imported helpers.

In a `monad.computation.v2` document the plan records each grouped occurrence's `activity.groups` in declaration order, `previous` as null and `predecessors` as ascending distinct earlier slots. For each claimed group, look up its most recent occurrence on that receiver. Collect those predecessors before updating any group. Two groups can name the same predecessor. A serial `after` edge is independent of this calculation. Completion roots start with the result and add each distinct outstanding group or legacy resource tail once in slot order. Projects using only the older contracts retain `monad.computation.v1`.

For `AdvanceBoth`, slots 5 and 6 have no conflicting predecessors. Slot 7 takes labels from slots 3 and 4 and waits for 5 and 6. Both group tails coincide with result 7, leaving just one root. The generated `api.json` records the grouped calls under the export's `access` array. Match each `id` to the export's graph node for its source location. The API uses `monadsharp.library.v2` when any exported plan includes a grouped call. Exporting only legacy functions keeps both documents at v1, even when other functions in the same source use groups.

The [reference runner](../PlanRunner/README.md) validates the whole document before dispatch. Its terminal bindings support invocation-local ordering only. Selecting a grouped `Pause` fails closed before the first prompt. A separate supported export such as `Echo` can still run in the same valid v2 document. An invalid predecessor or root anywhere in that document prevents either export from running.

The [contract probe](../ResourceContract/check.py) compares the plan with manifests and emitted API metadata, including a [guarded imported helper](../ResourceContract/Rules/Shared/Helpers.msf), reordered group names, malformed declarations, and two project bindings of the same source. It exercises the runner's acceptance and refusal paths. For actual contention across invocations, run the [provider tests](../ResourcePilot/Checks.cs) and [runtime checks](../ResourceChecks/README.md).

## Independent Give requests

An ordered hook such as `ordered ledger(charges, totals) text Post(text total);`
claims both groups on one receiver. The grouped form takes 1 to 16 distinct
identifiers. Omitting parentheses claims the whole receiver. Within a link
the declarations for a receiver must agree on grouped or whole access.

Within a request the graph orders conflicting operations. A skipped callback
never enters the queue. After predecessors, guards, completion dependencies
and input values settle, an enabled ordered callback enters the shared queue.
Across requests, queue arrival determines the order of conflicts. Disjoint
groups can overlap. A queued whole-receiver claim blocks later arrivals,
including previously unseen groups. No claim covers the entire request.

All EntryRunner instances constructed from one Link share an
[EffectDomain](../MapExecution/EffectDomain.cs). If separate links use the
same physical receiver, supply the same domain when constructing their first
runners. The domain enforces a consistent mapping between logical receiver
and scope names. Hosts must assign these identities honestly. For example,
with a binding scope of `book`, use `domain.Scope("book")` for cooperating
direct calls via Run, RunExclusive or RunAsync. All three use one queue.
Synchronous callbacks execute on their calling thread. Use RunAsync for a
task whose lifetime extends beyond the callback return.

A canceled waiter leaves the queue. An admitted callback releases its
claim after return and result snapshot or exception unwinding. Cancellation
does not interrupt synchronous work or roll back a completed write. A fault
on one request does not poison the next. Same-scope reentry is rejected.
Host code must avoid cross-scope cycles. The scope coordinates cooperating
in-process users only. Pure and read callbacks do not acquire these claims.

## Synchronous and asynchronous handoff

The [runtime queue](../Runtime/ResourceScope.cs) can grant a request while it enters the queue. A blocked caller gets a signal registered under the same lock that grants ownership. Immediate admission needs no signal. A whole-receiver request at the head checks for held groups directly. Once a pending whole-receiver request is encountered, no subsequent group can pass it.

A synchronous waiter may observe a quick grant during a bounded `SpinWait` before its first yield. It then falls back to waiting on the signal with the cancellation token. An asynchronous waiter awaits without holding a worker. Both recheck cancellation before calling the provider and release a raced grant even if the caller has already observed cancellation. Callbacks still execute outside the queue lock.

[ResourceChecks](../ResourceChecks/Program.cs) exercises cancellation before a grant, after admission and during handoff, with an exclusive waiter between two otherwise independent groups. It also checks that every claim is reusable after either side wins the race.
