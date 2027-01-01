# Give roadmap

[North star](docs/north-star.md) · [Decision register](docs/decisions/README.md) · [Design notes](docs/design/README.md) · [Implementation evidence](GIVE_SCORECARD.md) · [Language reference](Experiments/DeveloperPreview/Language.md)

This is the priority list. The [architecture guide](docs/README.md) connects decisions, experiments and open questions. The [research log](GIVE_ROADMAP.md) keeps the experiments and worked examples.
A roadmap item describes work left to do. Check the exact execution path before claiming support.
See [ADR 0008](docs/decisions/0008-give-identifiers.md) for the Give toolchain
and saved format migration.

**Assigning work?** Start with the [ownership map and first assignments](docs/work/README.md).
It separates syntax services, binding, model verification, scheduling,
CIL and Native AOT, WebAssembly, and CPU/GPU placement. Check the assigned
revision before treating a finding as an open implementation task.

## Now

### P0. First-class syntax trees and a shared semantic model

Accept parsed and programmatically built Give trees in one compilation.
Make the same resolved facts available to later passes, tools and lowering.
Revisit dependent questions when new information arrives. Preserve the
independent model-to-target stage. [Decision](docs/decisions/0007-frontend.md) ·
[Design](docs/design/009-frontend.md) · [Acceptance matrix](docs/specs/frontend.md#acceptance-matrix)

Keep [the same program built two ways](docs/specs/frontend.md#first-delivery) as a regression check.
Construct it without text, infer `Id(Foo(n).Get())`, change one literal,
print the new source and verify both generations. Keep the original tree usable.
Require [safe grouping and token boundaries](docs/specs/frontend.md#construction-and-printing)
on both paths. Direct and printed trees must agree even when losing a pair
of parentheses would change 20 to 14 or introduce overflow.

**Semantic consistency remains P0.** Development [generic loop checks](Experiments/GenericForeachChecks/README.md)
now include grouped sources, immutable aliases and nested helper results.
Carry the same substitution checks through parsing, binding, model construction and execution.
Remove [source-size cutoffs](docs/decisions/0002-values.md#compilation-scale)
that force a rewrite. Use [generated comparisons](docs/specs/composition.md#source-size-and-representation)
to catch the next failure, including programs larger than one model body.

Keep [audit items S01 through S07](docs/specs/semantic-audit.md) at P0,
including inference across scopes and nested types, open generic expressions,
grouped cursor bounds and bounded calls. Include the common block rules from
S16 across functions, branches and loops. Preserve genuine control-flow checks.
Keep the [22 paired programs](docs/specs/semantic-probes.md) as regression controls.

### Language and libraries

- **Compose any compatible `T` at every ordinary use.** Generate producer and consumer tests for user records, generic values, collections and scalars. Alternate indexing, member lookup and calls without introducing temporary variables. Require an explanation for every difference. [Composition requirements](docs/specs/composition.md) · [Boolean checks](Experiments/ExpressionChecks/Program.cs) · [Integer checks](Experiments/LanguageChecks/ValueMatrix.cs)
- **Carry nested values through the whole program.** Extend the [direct and named projection checks](Experiments/ArrayChecks/Components.md#nesting-and-width-limits) to the debugger and each selected target. The Give caller can already walk 32 nested arrays either way. Compare values and the first failing index. Check publication of a whole value against the host layout rules. [Design](docs/design/002-composition.md) · [Component requirements](docs/specs/composition.md)
- **Keep ordinary code viable at scale.** Remove the need for artificial loops, forced reads and hand-encoded stacks. Check live memory, reconstruction work, cancellation and explicit exhaustion on a compiler input and an independent library. [Large loops](Experiments/LinearColumnChecks/README.md) · [Partitioning](Experiments/ScaleChecks/README.md)

### Model, compiler and runtime

- **Protect the two compilation stages.** The development compiler [accepts source or a saved model](docs/decisions/0001-compilation.md) with an explicit selection. Extend coverage beyond today's scalar, pipeline and Console subsets. Preserve the numeric `cil,wasm` pair and distinguish checked packaging. Keep direct C dormant. [Command decision](docs/decisions/0001-compilation.md#command-compatibility) · [Delivery checks](docs/specs/execution.md#target-selection)
- **Preserve automatic parallelism through refactoring.** Use the same inventory order inline and through libraries. Count skipped reads, shared pure scans, outstanding requests, simultaneous CPU work and ordered writes independently. [Dispatch](Experiments/WorkerChecks/Dispatch.md) · [Schedule checks](docs/specs/execution.md#observable-execution)
- **Keep CPU intrinsics and adaptive CPU/GPU placement under test.** Verify ordinary execution, hardware-disabled execution and mixed placement against the same inputs. Keep timing and eligibility separate. [Hardware design](docs/design/004-hardware-placement.md)

### Compiler written in Give

- **Close browser compiler and playground gaps.** Compare the same edits with the reference compiler, both [browser compiler profiles](Experiments/BrowserWasm/README.md#verify) and the [packaged playground](Experiments/DeveloperPreview/Release.md#browser-compiler-and-playground). Check refusal locations, fault codes and recovery after the next edit. Keep the smallest disagreement as a regression case. [Delivery design](docs/design/007-delivery.md#browser-compiler-and-playground)

- **Compare generated syntax with the frontend.** The [isolated pilot](Experiments/SyntaxGeneration/README.md) generates nodes, factories, visitors and rewriters. Compare its constructed and printed documents with the [frontend checks](Experiments/FrontendChecks/README.md). Use [browser edits](Experiments/BrowserSyntax/README.md) to check that the compiler points at the right occurrence after a repair. Keep production builds independent of the generator.

- Compare typed frontend stages against the reference on the same files. Establish the first independently verified declaration and signature boundary. Keep a small counterexample and a second application for each language gap. [Bootstrap plan](docs/design/005-bootstrap.md) · Fixed integration fixture (`Experiments/SelfHosting/README.md`)

## Next

### Semantics and verification

- Apply the [incremental analysis checks](docs/specs/frontend.md#incremental-analysis) to range edits, full replacements and unchanged callers with edited dependencies. Measure allocation and snapshot lifetime separately. [Roslyn evidence](docs/research/roslyn.md)
- Review the [generator checks SG01 to SG06](docs/design/010-syntax-generation.md#graduation-criteria) before adopting any output. Rebuild twice from the same inputs, compare the hand-written expectations and inspect the cost of deep groups and wide calls. Record which work still belongs to the host.

- Resolve when a receiver must complete. Compare a field, a helper and a member with an unused fault and a required validator. Define the compatibility transition before changing saved behavior. [Receiver question](docs/design/003-receivers.md)
- Extend [independent translation checks](Experiments/TranslationChecks/README.md) from selected proofs to more library calls, loop partitions and grouped reductions. A changed fault, validation or early start must fail the check even with identical output.
- Carry the same closed calculation through a required constant, a runtime binding and repeated demands. Test rebinding and a skipped fault before expanding reuse across calls. [Reuse questions](docs/design/006-reuse.md)

### Delivery and tooling

- Track one source application through selected target, testing, debugging and distribution. Start with the print shop (`Experiments/OfflineKit/Split/Kiosk.gv`) and its pure price library. Distinguish a compiled application from a checked player. Publish the first missing capability per target. [Coverage plan](docs/design/007-delivery.md)
- Make [live stops, recorded execution and compiler evaluation](Experiments/Editor/DEBUGGING.md) explain which input, obligation or resource is blocking progress, with original declaration and call site when known.

## Later

### Libraries and applications

- Extend [text, binary, time and collection APIs](Experiments/DeveloperPreview/Libraries.md) using a compiler, inventory system and packet-processing library as independent callers. Test short buffers, invalid text, partial progress and borrowed lifetimes.
- Exercise the [host contract](Experiments/Computation/ApplicationBoundaries.md) across multiple requests. Make cancellation, acknowledgment and unknown write outcomes visible before promising recovery on durable resources.
- Close the [bootstrap cycle](docs/design/005-bootstrap.md) and reproduce it from a documented starting toolchain. Track remaining host logic explicitly.

## Ideas & Explorations

### Libraries and applications

- [confirm] Compare [portable BCL contracts and host adapters](docs/design/011-portable-bcl.md). Use the checkout compiler's opt-in duplex profile to run [one calculator model on CIL, Native AOT and Wasm](Experiments/PendingWasm/README.md#run-one-model-on-three-targets). Check [source and saved models](Experiments/PendingWasm/compiler_checks.py), existing Console order and required grants before I/O.

### Language and execution

- [confirm] [Explain what changes when code is edited](docs/design/009-frontend.md#what-could-give-explain-beyond-the-source-tree). Connect source, obligations and plan dependencies to optional execution evidence. Start with the same input and result, once with a supplier call and once without it.
- [confirm] Compare compact shared nodes, lazy position views and small-node interning on measured Give workloads. Require evidence that they improve memory or responsiveness over a simpler immutable tree.
- [confirm] Compare recursive values with typed arenas and checked references. Keep this separate from finite nested collections.
- [confirm] Evaluate floating-point contracts, higher-order generic constraints and escaping closures against the [language inventory](Experiments/LanguageBreadth/Surface.md).
- [confirm] Evaluate portable accelerator packaging once [mixed execution](docs/design/004-hardware-placement.md) preserves the application's quotas, diagnostics and cancellation on each supported host.
