# How long does a borrowed value live?

**Feasibility study.** [Labels.gvs](Examples/Labels.gvs) returns a record with a number and a read-only window into the input. A second helper consumes the record. The window can travel through the private call and a local function while the owner holds the buffer stable. Nothing in this experiment grants a public entry the right to hold onto borrowed storage.

The useful distinction is between the type of the eventual result and what evaluating it may still read. In [Obligations.gvs](Examples/Obligations.gvs), `Validated` returns the literal `7`. A validator still needs to look at the first byte. Deferring that number without completing the check would let a view escape inside a suspended computation.

## Try it

Run from the repository root with .NET 10. The first command builds the isolated adapter and runs the tests. Its `.gvs` inputs use an experimental subset of Give. The installed editor, `.gv` compiler and saved formats have no trial switch.

```sh
dotnet run -c Release --project Experiments/ScopedBorrows/Study
study=Experiments/ScopedBorrows/Study/bin/Release/net10.0/ScopedStudy.dll
labels=Experiments/ScopedBorrows/Examples/Labels.gvs
obligations=Experiments/ScopedBorrows/Examples/Obligations.gvs
dotnet "$study" run "$labels" Inspect 07 300 false
dotnet "$study" run "$labels" Inspect 07 300 true
dotnet "$study" run "$labels" Inspect 64 300 true
```

The bytes are hexadecimal. The first call returns `7` without visiting the invalid window. The next call requests that window and fails with `Bounds`. A number of 100 (hex `64`) fails the receiver contract before the window can fail. Each failure exits with status 1. Try the examples individually in a shell that stops on errors.

```sh
dotnet "$study" defer "$labels" Later bytesToKeep 072A2B 2
dotnet "$study" defer "$labels" DeferredNumber number 07 300
dotnet "$study" defer "$obligations" Outer - "" -1
dotnet "$study" after "$obligations" Validated -
```

`Later` explicitly completes `Retain(label.value)`. The host then clears the original buffer, yields, and reads `42` from the copy. `DeferredNumber` completes only the validated number, so the result is `8` and there is no byte copy. `Outer` returns `17` because its projection never reaches the invalid child. A dash means no preparation. The last command refuses to suspend the still-unchecked `7`. Change the dash to `score` to inspect the detached result.

| Question | Trial rule | Adversarial case |
| --- | --- | --- |
| What can a helper receive and return? | Immutable scalars, views and private records. Every record containing a view or another scoped record must itself be `scoped`. | A plain wrapper around a scoped child is invalid even if never called. |
| What does projection demand? | Receiver validity and the selected field, including validators on its path. A field and its validator share the same producers. | `Outer` ignores a bad child. `CheckedChild` fails when the chosen child's validator sees zero. |
| Can a local function capture a view? | Its body must stay in the same verified synchronous call family. Capture preserves the original producer. | `First` can read a captured window inside the callback. The deferred read is rejected. |
| What can cross release? | Completed owned values and a residual graph with no remaining borrowed inputs. | `Depending` retains a window but also reads the original input later. It still fails. |
| When can the split force a value? | It must already be required on every path before any independent failure. Unproven cases stay synchronous. | `OptionalCopy` and `NoCopy` could make a dormant fault visible. `EarlierFault` and `Guard` could reorder errors. `BothPaths` reads once and succeeds. |
| What releases the input? | The synchronous host closes the lease on success, fault, refusal, cancellation and observer exceptions. It hands off a continuation only after successful cleanup. | A cleanup fault alongside a primary fault preserves both in that order. |

## Inspect the two representations

```sh
dotnet "$study" show "$labels" Inspect
dotnet "$study" before "$labels" Later bytesToKeep
dotnet "$study" after "$labels" Later bytesToKeep
```

The [source adapter](Study/GiveSource.cs) recognizes `scoped record` by token position and reuses the Give parser. It translates private typed functions, immutable locals, expression lambdas and a small set of pure operations into [typed definitions](Model/ScopeModule.cs). The latter can also be authored directly without the compiler or runtime. Every body, call, layout, validator and result is checked, including dormant code. Argument and instruction numbers start at one. The verifier rejects recursive layouts, dependency cycles, unapproved operations and unknown field or operation signatures.

[Specialization](Model/Lowering.cs) substitutes each formal with its original producer. A product carries fields separately. Selecting a field inserts its validator as a `Require` dependency. A conditional carries the guard to each field. The closed stage contains only demanded candidates. A conservative backward traversal includes both alternatives, the guard, the validator and any captured producers. It severs only the explicitly completed value. A second check rejects preparation unless the computation is unconditionally demanded before any potential earlier fault. Stage inputs name original argument numbers, with zero reserved for the completed value. The host checks this mapping before release.

Each command prints one ordinary verified model. The synchronous and preparation stages here use `checked.views.1` with an **owned** byte port and local views. The resumption uses `checked.owned.1` and sees just the copied bytes. The [separately authored listing](Examples/Inspect.gasm) puts a single check outside the selection. Both graphs reproduce the same checked observations. [Public replay](check.py) converts text to compact GML, package JSON and back. It runs each graph through [RequestHost](../RequestHost/) in checked and guided modes.

```sh
dotnet build Experiments/Library -c Release
dotnet build Experiments/ModelLanguage/Tool -c Release
dotnet build Experiments/RequestHost -c Release
python3 -B Experiments/ScopedBorrows/check.py
```

The [stack callback](Study/CallbackHost.cs) separately uses the runtime's [BorrowedBytes](../Runtime/BorrowedBytes.cs). A cached view is an offset and count into the active window or a completed copy. The borrowed span remains on the stack. Only an evaluated `Retain` copies a selected range. The caller must keep the input stable until release. The study uses the existing 1,048,576-byte library boundary to compare with transported inputs. Transport still snapshots buffers. The [controls](Study/Program.cs) include empty and poisoned buffers, validator-only dependencies, 128 concurrent resumptions, cancellation, cleanup errors, exact typed failures and malformed [source and model](Study/Adversarial.cs).

## What a port still needs

- **Current production behavior.** An ordinary private `view` helper can inline in a single source plan. Packaging its retained signature fails with `GV4002`. A view field fails with `GV2004` in a standalone plan and `GV4004` in a package. Capturing a view in a local function fails with `GV2038`. Capturing `Retain(view)` is supported today. These outcomes are checked separately from the trial.
- **Limits of the evidence.** No public loan, mutable alias, provider call, arbitrary async body, disposal syntax or cross-module lifetime is introduced. The host accepts one borrowed input followed by `int` and `bool` arguments and at most one completed result before suspension. Its physical owner never crosses an `await`. The model can distinguish several borrowed inputs, but the callback does not expose that feature. The experimental adapter specializes pure private calls, with 32 parameters, 64 fields, dependency depth 64, 256 slots per definition and 4,096 specialization visits. Those are local implementation budgets. The closed plans must also fit the selected existing profile.
- **Decision for reusable calls.** A retained-call design needs a verified relationship between result fields, validators, deferred environments and owner parameters. It must validate summaries independently of the source compiler, carry them across linking and invalidate dependent callers when they change. Specify cancellation, ordered effects and cleanup ownership before admitting asynchronous providers. Preserve one check per demanded receiver and demand only the selected fields. Any new public representation would need an explicit profile and both readable and compact encodings. The in-memory terms and split mapping here have no wire identity.
