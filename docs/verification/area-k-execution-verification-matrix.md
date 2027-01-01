# Area K execution verification matrix

Thread 2 checks [composition](../specs/composition.md) and [observable execution](../specs/execution.md)
with the [execution checks](../../Experiments/ExecutionChecks/Program.cs). The evidence covers
the checkout on Windows x64 with SDK 11.0.101, .NET 10, Node.js 26.7.0 and Z3 4.15.4.
It covers the numeric emitter APIs and the named runtime paths. CLI selection,
interactive delivery and released packages need their own checks.

## Reading the results

- **Verified** means the listed observations matched an independent expectation.
- **Failing** means an admitted case differed from that expectation. Keep its smallest input,
  expected and actual observations, command and first failing boundary here until repaired.
- **Unsupported** means a required capability was explicitly refused. A correct refusal can pass a test.
- **Untested** means this suite supplies no execution evidence for that combination.

The [oracle](../../Experiments/ExecutionChecks/Oracle.cs) uses unbounded integers, explicit
width checks, signed quotients computed from magnitudes and hand-written failure codes.
Each path must return the same expected status and payload, including zero payload on
a compiled failure. CIL and Wasm share scheduling code. Agreement alone cannot detect
a shared scheduling error. These rows are finite tests, separate from the proofs below.

## Target coverage

| Group and scope | Checked | Prepared | CIL | Native AOT | WebAssembly |
| --- | --- | --- | --- | --- | --- |
| `arithmetic` · 6,658 signed 32-bit cases, grouping, checked narrowing, shifts, guards, short circuits, competing faults and invalid cells | Verified | Verified | Verified | Verified | Verified |
| `wide` · 980 signed 64-bit cases including minimum divided by −1, remainder and odd values above 2⁵³ | Verified | Verified | Verified | Verified | Verified |
| `loops` · 330 balances, empty and skipped ranges, early stop, dormant division and overflow | Verified | Verified | Verified | Verified | Verified |
| `model` · 14 print-shop requests on an independently authored graph, including a retry after overflow | Verified | Verified | Verified | Verified | Verified |
| `bytes` · 10 reads of a 1 MiB snapshot across a 64 KiB page boundary and at both ends | Verified | Verified | Verified | Verified | Verified |
| `mutations` · seven changed arithmetic arms, each with a specific counterexample | Verified | Verified | Verified | Verified | Verified |
| `model` · source and pinned Rates library, stale pin and changed price | Verified | Verified | Untested | Untested | Untested |
| `recovery` · demanded and dormant fallback in the numeric example below | Verified | Verified | Unsupported | Unsupported | Unsupported |
| `permission` · failed validation blocks a forwarded write, including a missing-edge mutant | Verified | Verified | Untested | Untested | Untested |
| `schedules` · reversed provider replies, fault priority, held read, queued withdrawal and deadline | Verified | Verified | Untested | Untested | Untested |
| `calls`, `visits` · call and shared visit limits, cleanup, cancellation and observer failures | Verified | Verified | Untested | Untested | Untested |
| `memory` · checked entry slot, logical data, output and payload quotas | Verified | Untested | Untested | Untested | Untested |
| `recording` · clipped scalar trace, independent terminal outcome and quota | Verified | Untested | Untested | Untested | Untested |

No observed case is classified as Failing. The five unmutated differential groups
contain 7,992 rows per path. The seven source mutations and the permission mutation
are deliberate negative controls.

[The driver](../../Experiments/ExecutionChecks/Differential.cs) reopens both scalar and entry
documents. It runs checked and proof-guided scalar execution, then checked and
prepared entry execution. The source cases wrap the same calculation with a record
for the scalar ABI and positional arguments for the entry ABI. The price and byte
graphs supply the same body to both readers without source. The extra proof-guided
scalar run is separate from the prepared entry runner.

[The target checks](../../Experiments/ExecutionChecks/Targets.cs) emit twice to check image
stability. They call the generated managed `Run`, publish its exact DLL through an
isolated copy of the [numeric host](../../Experiments/NumericHost/Program.cs) and run the
native binary. A module initializer rejects a dynamic-code host.
[Node](../../Experiments/ExecutionChecks/run.cjs) validates the Wasm module, checks for
zero imports and a single `run` export, and preserves 64-bit cells as BigInt.

## Reproduce the unsupported operation

Run `dotnet $checks --filter recovery` after the build below. The
[fixture](../../Experiments/ExecutionChecks/BoundaryChecks.cs) uses this entire program.

```give
int main(int n) { return Recover(80 / n, 14 / (n - 1)); }
```

Inputs 0, 1, −2147483648 and −3 give −14, 80, 0 and −26 on both runtime paths.
The numeric CIL and Wasm emitters both reject the reopened model before returning an image.

```text
GV3010: give.numeric.v1 cannot lower Recover (int) at main slot 8.
```

Native AOT needs that CIL, so this refusal blocks the native route before publication.
Areas E and F own the numeric emission boundary. When support changes, replace the
refusal check with the same four expected results on each newly admitted route.

## Proof obligations and negative controls

| Check | Evidence and limit |
| --- | --- |
| [Guard and price checks](../../Experiments/ExecutionChecks/ProofChecks.cs), ADR 0004 | Verified ten guarded additions against independent interval endpoints. Moving each guard by one admits an overflowing input and must withdraw the proof. Check the price at all 12 residue classes. At 322122540 labels the price fits. At 322122541 it overflows. |
| [Integer laws](../../Experiments/ExecutionChecks/Obligations.smt2), COMP-01 and X15 | Proved four statements in quantifier-free linear integer arithmetic. Each requires satisfiable premises, no counterexample and a counterexample after weakening the rule. The proof covers guarded addition, started-dozen rounding and the price boundary, reassociation when both intermediate pairs fit, and disjoint merges of at most three contributions in [−715827882, 715827882]. It assumes the stated equations and subset sizes. It does not certify the compiler or scheduler. |
| [Arithmetic mutations](../../Experiments/ExecutionChecks/Arithmetic.gv), COMP-01 and X08 | Change addition, shift signedness, the required check, branch polarity, grouping, fault order or widening. Each selected arm must produce its predicted wrong answer or failure. A build rejection, trap or different fault fails the test. |
| [Permission and reply order](../../Experiments/ExecutionChecks/FailureChecks.cs), X07, X09 and X10 | Removing the success edge lets the ledger see a rejected value even though both runs report Contract. Hold both reads, observe the first settlement and reverse replies. Require the left fault by object identity and no post on failure. With one credit, expire the deadline after dispatch and drain the admitted read without starting its queued sibling. |
| [Reader and resource limits](../../Experiments/ExecutionChecks/ResourceChecks.cs), COMP-04 and X12 | Verified the shared record reader at 32 levels and 256 leaves, with independent refusals at 33 and 257. The byte fixture rejects a literal one byte over 1 MiB. These are representation limits. The runtime checks three demanded calls, five shared visits and a seven-byte UTF-8 value requiring 14 logical data bytes. Check one short, exact admission and later reuse. Physical process exhaustion is untested. |
| [Recording](../../Experiments/ExecutionChecks/BoundaryChecks.cs), X12 | Repeat a 4,096-event prefix during a 5,000-visit calculation. The later division stays outside the prefix. Check both success and the terminal divide fault, then enforce a 4,999-visit limit while recording. |

## Run focused checks

Use a .NET SDK that targets .NET 10 and Node.js. From the repository root, restore
the test project once on a fresh checkout. Native runs also need the platform linker
and Native AOT packs. The private host restores once per invocation and publishes
one image at a time. Omit `--aot` for a run without native coverage.

```powershell
$project = 'Experiments/ExecutionChecks/ExecutionChecks.csproj'
$checks = 'Experiments/ExecutionChecks/bin/Release/net10.0/ExecutionChecks.dll'
dotnet restore $project -m:1
dotnet build $project -c Release -m:1 --no-restore
dotnet $checks --filter arithmetic,wide,loops,model,bytes,mutations --aot
dotnet $checks --filter permission,schedules,recovery,recording,layouts,memory,calls,visits,proofs
```

For the four formal obligations, put the Z3 executable on `PATH` and run
`dotnet $checks --filter solver`. A timeout, unknown answer or missing solver fails
that group. Running the executable without options selects every group except the
optional solver and omits Native AOT. A failed group exits nonzero and reports the
first mismatch. Other selected groups continue.
