# Which list can a method accept?

This additive experiment uses the checked container family in `Experiments/FrozenOwnership`. It proposes no Give syntax or wire format. From the repository root run

```sh
dotnet build Experiments/FrozenContracts -c Release -m:2 -nr:false --artifacts-path tmp/contracts
dotnet tmp/contracts/bin/FrozenContracts/release/FrozenContracts.dll
```

## Capability before effect

| Required contract | Readable actual | Writable actual | Frozen actual |
| --- | --- | --- | --- |
| Readable | yes | yes | yes |
| Writable | no | yes | no |
| Frozen | no | no | yes |

This table applies after nominal and element compatibility. Only one list family is analyzed. A method taking a writable list keeps that requirement even if its current implementation only reads. Accepting frozen values requires an explicitly narrower capability or private inference.

`Lists.cs` exercises three cases. A writable instance supports edits. Freezing it consumes the writer, leaves other instances writable and returns a separate frozen type. Every `ImmutableSeries` instead begins life with proven frozen storage through the previous study's checked family. All three share a sealed `ReadList` projection with just Count and At. The projection cannot be downcast to recover the writer. While a writer exists its edits remain visible through that projection. Read permission alone gives no stability guarantee.

## Checking calls

Each method has a receiver at position 0 and up to 15 list parameters. Slot −1 is a fresh private writable list per invocation. Facts represent the union of possible behaviors, including dormant branches. Names never imply safety.

* Private ports may start inferred. Reads require only the shared projection. Writes require a writer. Escaping a borrow is forbidden. A direct escape requires a writer unless the port explicitly retains a frozen value. Record writes and escapes in separate bit masks.
* Substitute actual slots for formal slots at every call. Union effects for repeated arguments. A write mapped to the fresh local remains internal. Reject a local escape, including retention through a helper. Propagate external effects and import reachability separately.
* Public methods and imports must declare capabilities and effect bounds. Check every public body against its bounds. Callers always see the published bound, so changing a body within the bound cannot relax their obligations. Imported bodies are unavailable and no import is executable during staging, even with an empty effect declaration.
* Repeat to a fixed point. Each inferred port can specialize once, effect bits only accumulate and conflicting requirements fail. Cyclic call edges therefore have a bounded effect analysis. Termination of the represented methods is a separate obligation.

A method may accept a frozen receiver while editing parameter 1, reading a clock or retaining a frozen argument. None of those calculations passes the constant-effect gate. In contrast a helper can mutate a fresh local while constructing a value. `CanStage` requires known frozen actuals, no externally visible writes or escapes, no clock, file or network effects, and no reachable imports. Unknown facts, callees and effects fail closed. File-backed staging would require a separately authorized input snapshot with provenance. This experiment performs no external operations on behalf of analyzed methods.

## Limits

The checker assumes complete, typed, conservative facts. It covers up to 64 methods with 16 ports and 64 facts each. The C# runtime examples and the finite analysis are separate checks. This code neither infers facts from arbitrary host code nor executes user methods. Successful analysis grants no proof of result ownership, totality, deterministic primitives, safe dynamic dispatch or resource bounds. A compiler would have to discharge those obligations independently and validate the returned value. Type-level immutability additionally requires the complete storage and member proof from the ownership study.
