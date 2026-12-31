# Coordinating access to shared provider state

Run the standalone .NET 10 checks from the repository root.

```sh
dotnet run -c Release --project Experiments/ResourceChecks
```

[Program.cs](Program.cs) calls [ResourceScope](../Runtime/ResourceScope.cs) directly. The only project dependency is Monad.Runtime. No compiler, generated assembly, network access or credentials are needed.

## What a claim covers

A provider creates one scope for a shared state identity and reuses that scope across aliases and requests. Identical names on two distinct scopes do not conflict. Each request claims a set of groups together. A queued request can hold back later requests with overlapping group names, even while it is still waiting for another group.

In the chain test, one operation holds A. The next three requests ask for B+A, B+C and C in that order. All three wait. D can run immediately. Canceling a pending B+A in the separate cancellation test lets another caller use A while B remains occupied.

An operation that needs a stable view of a balance must hold the claim for the whole update. A provider can wrap the complete operation as follows.

```csharp
Task<int> IncrementAsync(CancellationToken token) =>
    scope.RunAsync(["balance"], async ct =>
    {
        int previous = await ReadBalanceAsync(ct);
        int next = checked(previous + 1);
        await StoreBalanceAsync(next, ct);
        return next;
    }, token);
```

The underlying methods here operate on state directly. Reentering the same scope during the callback is rejected, even with disjoint names. A different scope can be nested. No ordering across multiple scopes is inferred.

The compound test uses an in-memory integer. Two individually protected reads of zero occur before either protected write. Both write one. With the read and write inside one claim, 64 requests return 1 through 64 in queue order. The coordinator protects cooperating callers within this process. Persistence, rollback and coordination with other processes belong to the provider.

## What the checks establish

* **Names and binding** check ordinal spelling, argument limits and snapshots of caller-owned group arrays at binding and submission.
* **Ordering and identity** cover overlapping groups, aliases, disjoint work, separate provider objects, reverse group order and transitive queue conflicts.
* **Cancellation and faults** cover withdrawal before admission, holding all groups during asynchronous cleanup, token identity, synchronous and asynchronous failures, and later access after release.
* **Reentry** covers direct calls, child tasks, nested scopes and a child that captured an old execution context but enters after ownership ended.
* **Contention** exercises 96 requests and 64 grant-versus-cancellation races. Either race winner is legal. Each iteration verifies that another caller can reacquire both groups.

The driver controls entry and replies with task completion sources. It makes no elapsed-time assertions. A ten-second deadline per scenario detects deadlock. The stress cases sample schedules and do not exhaust all thread interleavings.
