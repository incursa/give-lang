# Two cuts, two suppliers and one ledger

Run this from the development checkout with the .NET 10 SDK. No service or installation is needed.

```sh
dotnet run -c Release --project Experiments/WorkerChecks -- --dispatch 2 8 3
dotnet run -c Release --no-build --project Experiments/WorkerChecks -- --dispatch 1 8 2
dotnet run -c Release --no-build --project Experiments/WorkerChecks -- --dispatch 1 7 1
```

The last three numbers are **first bin, second bin and worker ceiling** (1–3 including the caller). Choose bins from 1 through 999. Try 0 to see a contract failure, or bin 12 to overflow the conversion. Both failures suppress both writes.

[Dispatch.gv](Dispatch.gv) defines one entry, `Dispatch.Place`. It uses the [typed frozen stock](../../examples/collections/inventory/bins/typed/frozen/Stock.gv) and takes three packing lists as byte strings. Each byte adds tenths of a millimetre to a cut. A 255 ends its list. The first two lists add 7 and 9, and each cut also needs the common allowance of 2. The host offers 5 inches for the first missing bin and 3 for the second. It holds the replies, answers the second first if both were requested together, and acknowledges each ledger write with that cut's amount. The grants are explicit in [DispatchChecks.cs](DispatchChecks.cs). These are in-memory providers.

| Bins | Supplier calls in order | First amount | Second amount | Result |
| --- | --- | ---: | ---: | ---: |
| 2, 8 | 2, 8 | 1279 | 773 | 2052 |
| 1, 8 | 8 | 9 | 1281 | 1290 |
| 1, 7 | none | 9 | 3313 | 3322 |

For 2 and 8, the first amount is `5 × 254 + 7 + 2`. The writes are `Save(2,1279,2052)` followed by `Save(8,773,2052)`. Each requires the whole total. The second also requires the preceding write on the same receiver, even if the final addition asks for the second receipt first.

## Read the evidence

Compare the `held` order with `inline`, which substitutes the body of `Quote`
at each call. Both use the same packing lists and stock library. For bins 2
and 8, either reply order must give 2052 and the two writes above.

| Question | Control | What to check in the JSON |
| --- | --- | --- |
| What work was skipped? | `zero` and `inline-zero` use bins 1 and 7. In `supplied-zero`, bin 8 is missing. | Both stored hits give `skipped=2` and no reads. A stored zero and a supplied zero give `skipped=1` and `reads=[8]`. A stopped or failed order reports `skipped=null` because it can also leave work unstarted. |
| What work was reused? | Two subtotals need `Units(common)`. | Four `Demands` give three `Starts`, three `closes` and one successful reuse in `Hits`. Compare `ordinaryVisits=12` with `visits=9`. Equal bytes in separate input slots still require separate traversals. |
| Did CPU evaluations overlap? | The first visits of distinct packing loops meet at a barrier. | `Peak` and `gatedThreads` are both 1, 2 or 3 at the corresponding worker limit. A null `gatedThreads` means the control did not synchronize visits. |
| Did asynchronous waits overlap? | Hold both suppliers with one CPU worker, then change only the pending limit. | At capacity two, `held=2` before either reply. At capacity one, `held=1`. In both cases `StartsWhilePending=3` and the loops finish before the first reply. |

`same-key` requests two fresh offers for bin 2. `named` uses one quote
twice and receives one reply. The two `reads-fail` schedules release
the suppliers in opposite orders. Both must report the original first
supplier failure after both callbacks settle.

`saves` records attempts and `confirmed` counts acknowledgments. Canceling
the first save leaves one attempt and either one acknowledgment
(`cancel-save`) or an unknown write outcome after a lost reply
(`cancel-unknown`). Neither path retries or starts the second write.
In `receipts`, both writes succeed before their sum overflows. These
observations imply no rollback or durability.

## Use the runner

An existing C# host with a linked entry, provider callback and shared effect domain can opt in per request.

```csharp
using var budget = CpuExecution.Limit(2);
var runner = new AsyncEntryRunner(entry, provider, domain, maxPending: 2);
var work = new ReadyLoops(2);
var receipt = await runner.RunScheduledAsync(
    [2, 8, new byte[] { 3, 4, 255, 90 }, new byte[] { 6, 1, 2 }, new byte[] { 2, 0, 255, 100 }],
    work, token: cancellation);
Console.WriteLine($"{receipt} from {work.Starts} traversals and {work.Hits} reuses");
```

Use `Monad.Runtime` and `Monad.MapExecution`. Supply a fresh `ReadyLoops` for each invocation and read its counters after completion. Pass `reference: true` for checked execution. Existing `RunAsync` and `RunCheckedAsync` keep their original behavior. The ambient CPU policy limits spare helpers across related calls. Each external caller still supplies a lane. `maxPending` separately bounds admitted host operations per request.

[The scheduler](../MapExecution/EntryRunner.ReadyLoops.cs) considers up to 32 direct root calls to host-free integer helpers containing a loop, each fed by one existing integer, text or byte argument. It keys a successful result by the verified callee and input slot within this request. Equal bytes in different slots stay distinct. Even a host marked pure excludes a helper. A call quota, iteration options (including a user observer), or linked scalar composition keeps ordinary execution.

Required work can advance at a full host cap through unconditional arithmetic and strict host inputs. The analysis stops at guards, lazy arguments, observations, success edges and receiver predecessors. It can defer a pure traversal to reach sibling lookups first only when it proves the uses lead through arithmetic to one terminal receiver chain. A traversal that supplies a lookup key stays in place. Failures return to their own slots for normal failure selection and recovery. Individual traversals retain their original visit order. The host never partitions the lists or submits a map.

## Reproduce the controls

```sh
dotnet run -c Release --no-build --project Experiments/WorkerChecks -- --dispatch
dotnet run -c Release --no-build --project Experiments/WorkerChecks -- --dispatch --json
```

The first command runs checked and prepared cases, compares editable and reopened pinned packages, and checks the specialized package. The second runs the same suite and prints one JSON line per dispatch scenario. The fixture records callback indices 0 and 1 for suppliers, 2 and 3 for writes. The runtime log uses one-based occurrences in admission order. The fixture also records releases, cancellations, replies and cleanup. These payloads belong to this demo alone.

Only the tests synchronize visits. The custom three-number command uses the
public runner without a test observer and can reach a lower peak. Overlapping
managed threads establish concurrent evaluations. They provide no measure
of core utilization or speedup.

The [completion checks](CompletionChecks.cs) use the same price library as
source and as a reopened pin. An ordinary projection skips the audit.
A save in the same serial statement can run while the audit waits. Putting
the audit in a preceding serial statement blocks the save on failure, even
when a helper forwards an available value.

The [edge checks](DispatchEdges.cs) count all ordinary visits, including
library work. The exact visit budget permits both saves. One fewer visit
raises `IterationLimitException` before either save. The outcome is the
same with recording off or with a one-event log. The clipped prefix
contains only admission, so the caller must use the task for its result
and the provider for acknowledgments. See [X06 through X12](../../docs/specs/execution.md#observable-execution).
