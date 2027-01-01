# Executing linked Give entries

[EntryRunner](../MapExecution/EntryRunner.cs) runs one [linked entry](../BoundaryChecks/README.md) synchronously. The host supplies an operation dispatcher. No compiler, server or network is needed.

```sh
dotnet build Experiments/EntryChecks -c Release -m:2
dotnet Experiments/EntryChecks/bin/Release/net10.0/EntryChecks.dll
```

```csharp
var route = registry.Link(["Api.Route0"], bindings)["Api.Route0"];
var runner = new EntryRunner(route, Dispatch);
object answer = runner.Run([13, -1], token);
```

The dispatcher has signature `object Dispatch(HostBinding binding, object[] args)`. It must complete all its work before returning. The runner checks the definitions and binding contracts at construction, including dormant operations. The host must honor the declared effect, actual receiver identity, group exclusions across invocations and callback thread safety. A scope label is a contract. It cannot lock an external service.

## What a request demands

Every run validates all supplied arguments and creates fresh cells. A helper parameter aliases the caller's cell. Reading the parameter settles its producer once, including on failure. Reusing a call's result shares that occurrence. Two call sites allocate separate helper frames. Select demands only its chosen value. Ordered predecessors settle before guards. A false guard skips the operation and its After prerequisites. An enabled operation waits for After before asking for its inputs.

The example routes pass a header read and a body read into one shared math helper. Either field is possible in analysis. Each invocation requests just one. Authorization is a successful-completion prerequisite of the helper call, so a thrown denial blocks the reads. A zero return value needs an explicit branch to express denial. The ordered finish callback is a separate completion root gated on the answer. It must succeed even though the answer does not consume its value.

Ordinary failures drain independent roots before propagating the first fault in root order. Cancellation stops further admission at interpreter steps and around host calls. An in-progress synchronous callback must return or throw before the interpreter regains control. Completed effects cannot be undone. For mutable bytes and lines the runner snapshots both directions across caller and host boundaries. Integer operations use [CheckedInteger](../Computation/CheckedInteger.cs).

## Value positions and receiver checks

[ValuePositionChecks](ValuePositionChecks.cs) builds programs for six owned types, eight producers, ten uses and two predicate outcomes. Checked and guided execution must agree on all 960 cases. A shared host read runs once, an unused read stays dormant and array snapshots remain isolated.

[ReceiverChecks](ReceiverChecks.cs) builds a `give.entries.v3` model directly. It separates a validator dependency, a projection and a complete handoff. A host read in the spare field can fail. Editing a validator changes which invocations read it. Both versions preserve a separate ordered audit and the success condition on publication. The [source examples](../../examples/receivers/) show the difference from an ordinary v3 member. The [model review](../Computation/LanguageCoverage.md) explains which parts still need a language decision.

## Evidence and limits

The executable tests 100 routes and 400 requests through a parallel loop capped at four workers. Other checks cover absent and forged capabilities, duplicate reads and failures, grouped ordering, denied access, mandatory completion, cancellation, array isolation, checked arithmetic and 64 nested definitions of 256 slots. An explicit continuation stack avoids recursive CLR activation for each dependency. The registry bounds definitions and slots. Repeated calls can still generate many dynamic occurrences.

Registry update checks replace the complete definition set. Reordering the same Plan objects reuses summaries. A fresh helper body invalidates its transitive callers while unrelated summaries remain shared. A runner bound before an update continues to execute the earlier snapshot. No invocation cells are shared across requests or revisions.

[EffectChecks](EffectChecks.cs) exercises two independent links sharing one
domain, conflicting groups in opposite orders, a canceled compound waiter,
a disjoint asynchronous operation, cancellation during provider cleanup,
whole-receiver exclusion, reentry and 512 concurrent updates. The tests
use explicit gates and observe the queue before releasing an owner. See
[resource scopes](../Computation/Resources.md) for the host contract and
[billing](../../examples/billing/) for a complete mixed application.
