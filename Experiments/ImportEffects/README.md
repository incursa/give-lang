# Import effect experiment

Run this package-free .NET 10 console from the repository root.

```sh
dotnet build -c Release Experiments/ImportEffects/ImportEffects.csproj
dotnet run --no-build -c Release --project Experiments/ImportEffects/ImportEffects.csproj
```

A successful run checks 20 rejections, three opaque cases, 456 scenarios and 3,040 schedules. It must also print an **expected divergence** for the lying provider. A missing counterexample or failed assertion exits nonzero. The program uses in-memory fixtures. It loads no external provider and changes no language or compiler behavior.

## Reading the output

Calls are numbered from zero in source order. Lowercase letters mark attempts, uppercase letters mark returns, and digits mark the end of a scoped drain. For example, `aAbB0` means call 0 returned, call 1 started and finished, then call 0 drained. An on-return provider settles at its uppercase event.

| Probe | Expected observation |
| --- | --- |
| Disjoint payment and mail | `aAbB0` is possible while payment drains. |
| Charge then balance read | Even a failed charge holds the bank until drain. The read can then run in `aA0bB`. |
| Serial charge then mail | A failed charge gives `aA0` with no mail attempt. |
| Lying charge | The advertised stock write hides a bank write. The allowed `aAbB0` reads 0. The physical order `aA0bB` reads 7. |

## Fixture API and coverage

- `Contract.Admit(target, review, claim)` checks the exact method, revision, artifact identifier, schema, completion and effect declaration. The host reviews completion independently. Missing precision falls back to an opaque, potentially failing import only with that reviewed boundary. An untracked lifetime is rejected. An opaque declaration can retain named touches.
- `Planner.Explore(calls, faults, serial)` enumerates event sequences for one to three calls. The fault mask selects failures at settlement. The output records failures and violations of claimed infallibility. Every common resource orders the two calls unless both declare a reviewed `SharedRead`. An ordinary read remains exclusive. Serial mode requires all earlier siblings to succeed.
- `Oracle.Legal` shuffles hand-authored physical scripts and checks occupied device intervals. It receives neither manifests nor planner decisions. Checks cover all ordered pairs of seven fixtures, three precise triples and one triple with an opaque middle call, both modes and all fault subsets. Precise fixtures require exact schedule sets. Opaque schedules must be physically legal and preserve the full fence.

The device map, artifact identifiers and review records are test inputs. Real use would require authenticated binding to the actual implementation, complete alias and access information, valid read-sharing guarantees and a completion boundary covering callbacks and cleanup. Matching metadata cannot establish these facts. The model covers selected calls with ready arguments. It does not simulate cancellation, rollback, external observers or general CLR execution.
