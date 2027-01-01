# Give north star

Give should make the simplest correct way to write a program a good way to run it in parallel.
A developer should be able to extract a helper, put it in a library and use it from
another application without adding an accidental wait or changing which failures are visible.

Picture a shop taking an order. A stored zero skips the supplier. Two missing items can
request prices together. While the replies are pending, the application can calculate
packing costs, share a scan used by both subtotals and still book the items in order.
The developer should be able to explain every skipped read, wait and completed write.
[The inventory example](../Experiments/WorkerChecks/Dispatch.md) exercises this on a bounded path.

## One program through two compilation stages

```text
Give text ⇄ syntax trees ◄── tools and other frontends
         │  1. Bind with project and libraries, share semantic facts, lower
         ▼
Verified computational model  ◄── independent model producer and verifier
         │  2. Compile for the developer's selected target
         ├── CIL ──► .NET JIT
         ├── CIL ──► .NET Native AOT ──► native executable
         └── WebAssembly ──► compatible host
```

The [frontend](decisions/0007-frontend.md) lets authors inspect, edit, print
and compile the same trees. Tools and lowering share the compilation's semantic model.
The [syntax pilot](design/010-syntax-generation.md) tests that contract independently.
The [computational model](decisions/0001-compilation.md) keeps typed values, guards, calls, completion,
failures, lifetimes and resource order. A checked evaluator can consume it directly.
A developer selects the deployment. A runtime can choose a safe execution strategy
within that deployment. A machine's speed or installed devices cannot change the program.

## What to protect

- **Compose by type.** Any expression producing a compatible `T` works in an ordinary
  value position requiring `T`. Each field access, call or index yields a value for
  the next operation. Apply the same rule through nested collections and user-defined
  types. Name the stage and resource that ran out. [Composition](decisions/0002-values.md) ·
  [Source and storage checks](specs/composition.md#source-size-and-representation)
- **Preserve independent readiness.** Skip unneeded work, share stable work and overlap
  independent work. A ready value alone cannot authorize a write. [Ordering](decisions/0003-execution.md)
- **Check what we rely on.** Validate inputs, evaluate required constants and verify
  proofs before using them. Explain every removed check. [Proofs](decisions/0004-verification.md)
- **Use the available machine.** Keep a correct portable path. Use intrinsics and
  divide eligible work across CPU and GPU when safe and worthwhile. [Placement](decisions/0005-placement.md)
- **Write real programs in Give.** A compiler that rebuilds itself and independently
  checked workloads should expose missing abstractions and unnecessary costs.
  Preserve ordinary C# interoperation. [Evidence](decisions/0006-evidence.md)

## Where each responsibility lives

| Area | Responsibility |
| --- | --- |
| [Language](../Experiments/DeveloperPreview/Language.md) and [compiler](../Compiler/) | Familiar syntax, one binding meaning, domain types, contracts and diagnostic locations |
| [Standard library](../Experiments/DeveloperPreview/Libraries.md) | Reusable collections, text, numbers, codecs and explicit interfaces to the environment |
| [Model](../Experiments/Computation/ModelBrief.md) and [runtime](../Experiments/MapExecution/) | Portable definitions, validation, demand, evaluation, budgets and host permissions |
| [Code generation](../Experiments/Library/) and [deployment](../Experiments/DeveloperPreview/Matrix.md) | Faithful execution of declared capabilities, precise refusal elsewhere |
| [Tools](../Experiments/Editor/README.md) and [distribution](design/007-delivery.md) | Create, test, inspect, step through and share a program from a fresh folder. Explain the same failure in the editor and [playground](design/007-delivery.md#browser-compiler-and-playground) |
| [Verification](../Experiments/TranslationChecks/README.md) and [measurement](../Benchmarks/README.md) | Independent evidence of meaning, cost and limitations |

## Non-goals

No language rule for a particular app, collection depth, benchmark or device.
No implicit I/O or privilege from a file. No promise of rollback from ordering.
No extra compilation target selected behind the developer's back. Direct C is parked.
C# remains useful for interop and as a reference implementation.

## From an idea to a supported feature

Start with the [roadmap](../ROADMAP.md) and [design notes](design/README.md).
Follow the [decision register](decisions/README.md) to the
[composition](specs/composition.md) and [execution](specs/execution.md) requirements,
then to tests and code. The [scorecard](../GIVE_SCORECARD.md) reports measured scope.
Keep the [longer vision and performance goals](../NORTH_STAR.md) as context for those results.
