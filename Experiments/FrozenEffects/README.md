# How much of an effect signature can stay implicit?

This study builds on `FrozenContracts` and the existing checked entry runner. All syntax below is exploratory pseudocode for **new APIs only**. Existing Give programs, imports, demand rules and package formats retain their current meaning.

```text
int Count(List self)
void Add(mut List self, int value)
void Copy(List self, mut List destination)
void Save(escape frozen List self)
int Lookup(List self) uses host.Ledger.Fetch
int CheckedLookup(List self) uses host.Verify, host.Ledger.Fetch
```

An unmarked list grants read access and promises no retention. Omitting `uses` in a new public definition promises no named host operation. Mutation and retention are separate upper bounds. `mut` permits writes through the marked port. Retaining a writer also needs `escape`. Retaining an immutable reference can use `escape frozen`. Frozen arguments cannot satisfy a writable parameter. Checked arithmetic and validation can still fail in an unmarked calculation.

Infer private receiver and parameter requirements, possible escapes and exact host names through the call graph. Check public implementations against explicit stable bounds. An import must state its host set even when empty. Its implementation cannot certify itself as safe to execute during compilation.

## What the executable checks

* **Aliases and local writes.** Each method has a receiver, list arguments and a fresh private builder. Substitute each formal slot's effects at every call, unioning repeated actuals. Writes mapped to the builder are internal. Reject any builder escape. There is no substitution rule for host names, so an append remains visible even when its helper writes only to the local builder.
* **Validation.** A validator is an ordinary call in the effect closure. A hidden write or undeclared host lookup is an error. A possible validation failure is independent of this summary.
* **Closures and generic calls.** The model specializes a known callback against an explicit ceiling on captures, parameters and host names. Check parameter compatibility and effect inclusion. Charge the target's contract at each use. A retained closure additionally retains its captures. Unknown targets, imported callback implementations and effects above the ceiling fail closed. An unused allowance never introduces a call.
* **Demand.** The static join takes the union of possible uses without evaluating arguments. A checked package calls a helper that drops its second argument. Its unused host read requires an exact binding but never runs. A failed `Require` prevents the first argument's fetch. The independent ordered append control runs exactly once per invocation through its own completion root.
* **Authority.** The optional `CheckRequirements` constraint checks names against all package host requirements. It has no provider or graph-writing API. The existing linker still checks signatures, resources and scopes against independently supplied bindings. Extra bindings disappear. A declared operation alone cannot execute.

## Reproduce

```sh
dotnet build Experiments/FrozenEffects -c Release -m:2 -nr:false --artifacts-path tmp/effects
dotnet tmp/effects/bin/FrozenEffects/release/FrozenEffects.dll
```

The program uses in-memory provider doubles. It never contacts an external service. Both checked and prepared entry paths run the demand controls.

## Scope

This is a finite effect analysis over supplied typed facts, with 64 host names, up to 64 routines, 16 ports and 64 lowered facts per routine. Bit zero is the receiver. List effects and the scalar host example are distinct analyses. Only host name inclusion is checked against the real entry graph. The model assumes complete facts and a trusted operation catalog. It has no parser, implicit code execution, arbitrary delegate inspection or production authority changes.

Before production use, derive facts from checked graph operations and capture analysis, bind signatures to exact imported definitions, and address open generic instantiations, dispatch, storage provenance, termination and resource limits. Any future build input mechanism would need separately authorized snapshots with provenance.
