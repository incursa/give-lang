# Incremental evaluation of Give Plans

[IncrementalRunner<T>](../MapExecution/IncrementalRunner.cs) evaluates one or more requested slots of a [Plan](../Computation/Plan.cs) and reuses prior successful calculations. The .NET 10 checks run three histories without a source compiler or Ninja. All three commands run all assertions, exit nonzero on failure and print the selected history as JSON.

From the repository root, run

```sh
mkdir -p tmp
dotnet build Experiments/IncrementalChecks -c Release -m:2
checks=Experiments/IncrementalChecks/bin/Release/net10.0/IncrementalChecks.dll
dotnet "$checks" > tmp/incremental.json
dotnet "$checks" --invoice > tmp/invoice.json
dotnet "$checks" --groups > tmp/groups.json
```

A homogeneous `text` plan also accepts typed string constants. The checks preserve exact Unicode and test reuse with equal operands. An empty value with a failed success prerequisite stays unavailable. A prior successful publication remains in the history.

## Decimal build actions

The [Ninja workload](../../Benchmarks/Ninja/README.md) uses three input slots and four actions. The checks construct its graph with `Plan.Create`, serialize it and load it into a fresh runner. The local operations parse signed decimal Int32 text with up to 64 characters before LF. Normalize, checked addition and checked multiplication return canonical decimal plus LF.

The default JSON contains the Plan, action names in slot order, counts and a history. Each entry includes the exact three input strings in seed, left, right order, the four last published outputs, the current result, attempted action events, skips and blocks. A failed assertion exits nonzero. Optionally check the event order and bytes with the workload's independent Python 3.10+ oracle.

```sh
python3 -B Experiments/IncrementalChecks/replay.py tmp/incremental.json Benchmarks/Ninja/oracle.py
```

The seed feeds `common` once. `left` adds its own input to that value and `right` multiplies by its own input. `total` adds the two results.

| Scenario | Input edit | Actions started | Current total |
| --- | --- | --- | --- |
| clean | 5, 2, 3 | common, left, right, total | 22 |
| noop | none | none | 22 |
| left-change | left becomes 4 | left, total | 24 |
| shared-change | seed becomes 7 | common, left, right, total | 32 |
| restat | seed becomes 007 | common, unchanged | 32 |
| restat-noop | none | none | 32 |
| failure | right becomes 4, inject a fault | right, failed | null, previous 32 retained |
| retry | clear fault | right, total | 39 |
| final-noop | none | none | 39 |

Across 36 action visits, 14 start. Twelve change a publication, one returns the same value and one fails. The remaining 21 cache hits and one blocked join do no arithmetic.

## Repeated invoices

[InvoiceChecks.cs](InvoiceChecks.cs) runs fourteen requests over checked Int32 arithmetic. Slot 4 computes the subtotal, 5 the tax, 6 the amount with tax and 7 the amount with shipping. The oracle uses fresh widened arithmetic for each requested value and checks actual callback IDs against an explicit schedule. The history has 18 starts, three failures, 28 hits and five blocked visits. It tests duplicate targets, deferred shipping edits, a tax revision with equal output, a new rate, explicit invalidation, fault recovery and overflow. A failed tax calculation can still return a valid subtotal.

## Publishing related values together

Sometimes consumers need two outputs from the same successful calculation. Use the optional third constructor argument to group action slots for the lifetime of a runner. For the invoice Plan, group the subtotal and tax.

```csharp
var runner = new IncrementalRunner<int>(plan, "int", [[4, 5]]);
```

- A request for 4, for 5, or for a consumer of either demands both. The runner evaluates members once in Plan order, allowing 5 to use 4 internally. Only explicitly requested successful targets appear in `Targets`.
- On success, all new entries become visible together. On failure, no member satisfies an external consumer. Even a cache hit is withheld. `Published` keeps the previous complete group for that computation revision, or no members after a cold failure. Independent actions and other successful groups can still commit.
- A retry recomputes discarded work. Invalidating one member forces that slot to run but preserves the last group snapshot. Failure leaves the invalidation pending. A new computation revision clears the entire old snapshot before execution.
- A `staged` event records a provisional calculation. A group emits `published` or `unchanged` only after every member succeeds. On failure, `withheld` marks successful calculations and hits excluded from the current results. `failed` and `blocked` retain their ordinary meanings.

Groups are disjoint sets of at least two Apply IDs. The runner rejects dependencies that would leave and re-enter a group, including through other groups, After prerequisites or either Select arm. This conservative check runs before any work. Group membership is a runner option outside the Plan wire format and is separate from resource claims on ordered effects.

[GroupChecks.cs](GroupChecks.cs) exercises twelve requests. A warm fault preserves the pair 10 and 11 while a separate group advances. A retry requesting just 4 commits the new pair 14 and 16. Other checks cover a later sibling finishing after failure, dependent groups, cycles, checked overflow, operation revisions and invalidation. Recovery is a retry on the same in-memory runner. There is no process restart recovery, durable store or rollback of host side effects.

## Calling the runner

Construct a runner for a fixed Plan and a single slot type. Supply every parameter and a complete set of named operation bindings on each request, even for dormant branches. For example, with a two-parameter integer Plan whose third slot applies Add, request both the first parameter and the sum.

```csharp
var runner = new IncrementalRunner<int>(plan, "int");
var add = new IncrementalOperation<int>("Add", "checked/1", 2,
    (_, x) => checked(x[0] + x[1]));
var run = runner.Run("totals/1", [3, 4], [1, 3], [add]);
```

- **Identity.** The runner owns one immutable Plan. A different computation revision clears all old entries after preflight. A changed operation revision forces that operation to run at next demand. Change the revision whenever callback semantics or captured configuration change. The runner cannot infer a delegate's implementation identity.
- **Freshness.** A hit also needs the exact ordered tuple of direct input values at the same slot. An unchanged output updates that tuple and allows consumers to hit. Calling `Invalidate(id)` forces one action to miss on its next demand. Descendants can reuse their entries only after the producer succeeds again.
- **Demand.** Duplicate targets and shared producers coalesce. Successful After edges precede value demand. Integer Select evaluates only the chosen arm. Effects and guards are rejected across the whole Plan. All supported operations are synchronous and pure.
- **Failure.** Read `Targets` for current successful requested results. `Published` includes historical outputs, even from dormant or blocked slots. A failed action stores no new key. Independent work continues. The next request retries a failed miss. Restoring an older successful input tuple can hit the last entry.

Slots must use immutable values whose default equality distinguishes every meaningful input difference. The built-in labels int and text require Int32 and String. Other labels rely on host attestation. One caller runs at a time. The cache is in memory and holds at most one entry per action. No filesystem state, timestamps, command hashes or persistence are modeled. The comparison covers logical events and bytes only. It makes no scheduling or speed claim.
