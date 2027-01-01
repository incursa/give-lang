# Give decision register

[Product roadmap](../../ROADMAP.md) · [North star](../north-star.md) · [Design notes](../design/README.md) · [Language reference](../../Experiments/DeveloperPreview/Language.md) · [Library reference](../../Experiments/DeveloperPreview/Libraries.md)

Use this register to answer three questions. What did we choose? Why? Which
program would catch a violation? A decision can be accepted while implementation
remains partial. A working experiment can still have an open design.

When sources disagree, use the versioned language or module contract to explain
an existing program. Use an accepted decision to guide new work. Record any
difference as a compatibility question before changing the old behavior. The
roadmap orders the work. A date, a benchmark win or a passing example cannot
settle a language rule.

## Settled decisions

| Record | Governs | First check |
| --- | --- | --- |
| [0001. Two compilation stages](0001-compilation.md) | Language → portable model → selected CIL, Native AOT through CIL or WebAssembly. [Source and model command migration](0001-compilation.md#command-compatibility) | [X01 to X05](../specs/execution.md#target-selection) and [migration checks](../specs/execution.md#compiler-command-migration) |
| [0002. Values compose by type](0002-values.md) | [Each operation consumes the preceding result](0002-values.md#how-expressions-compose) for every compatible type. Preserve nominal ownership, constraints and obligations | [Composition cases](../specs/composition.md) |
| [0003. Execution obligations](0003-execution.md) | Partial readiness, demand, sharing, serial permission, ordered resources, faults and cancellation | [X06 to X12](../specs/execution.md#observable-execution) |
| [0004. Trust and proof](0004-verification.md) | Validation, checked constants, theorems and verified transformations | [Library proofs](../../Experiments/LibraryProofChecks/README.md) |
| [0005. Adaptive execution](0005-placement.md) | Intrinsics, CPU workers, GPU placement, resource limits and recovery | [X13 to X18](../specs/execution.md#hardware-and-recovery) |
| [0006. Application evidence](0006-evidence.md) | Self-hosting, independent applications and comparable performance work | [Bootstrap](../design/005-bootstrap.md) and [measurement protocol](../../Experiments/DeveloperPreview/Matrix.md#performance-protocol) |
| [0007. Syntax and semantics](0007-frontend.md) | Parsed and constructed trees, occurrence identity, grouping, shared facts, dependency-driven analysis and rewriting | [FE01 to FE12](../specs/frontend.md) · [Roslyn findings](../research/roslyn.md) · [Generator pilot](../design/010-syntax-generation.md) |
| [0008. Give identifiers](0008-give-identifiers.md) | Compiler, assembly, editor and saved format names | [Migration and checks](0008-give-identifiers.md#migration) |

## Language decisions and gaps

Keep the identifiers in the [language inventory](../../Experiments/LanguageBreadth/Surface.md).
Each range below links to the original questions, including proposals that have
never been approved. The ranges cover all 129 existing items. Read the linked
source contract for exact current behavior. An older inventory label alone
cannot establish support or priority.

| Inventory | Direction to preserve | What needs a separate decision or more evidence |
| --- | --- | --- |
| [S01 to S10](../../Experiments/LanguageBreadth/Surface.md#1--source-and-everyday-editing) | UTF-8 source, case-sensitive identifiers, declaration collection before binding bodies, original diagnostic spans | Unicode identifier policy, formatting fidelity and recovery across edits |
| [N01 to N11](../../Experiments/LanguageBreadth/Surface.md#2--names-scope-and-packaging) | Namespace and declaration establish identity. Visibility, export and executable reachability are separate. Validate pins transitively | File-local scope, import aliases, compatibility of public signatures |
| [V01 to V14](../../Experiments/LanguageBreadth/Surface.md#3--primitive-values-and-representation) | Distinct Boolean, bit and fixed-width integers, Unicode scalar characters, owned bytes and scoped views | Floating-point semantics, absence, distinct scalar declarations, tuples, enums and unit values |
| [E01 to E17](../../Experiments/LanguageBreadth/Surface.md#4--expressions-operators-and-conversions) | Type-directed substitution, explicit narrowing, checked intermediates, short circuiting and local wrapping | Legacy integer truth, operator resolution, exact conversion and build-position coverage |
| [T01 to T08](../../Experiments/LanguageBreadth/Surface.md#5--strings-and-everyday-data) | Deterministic formatting, explicit encoding units, ordered joins and well-defined failure points | Large text costs, malformed input, consistent host and editor offsets |
| [F01 to F10](../../Experiments/LanguageBreadth/Surface.md#6--functions-members-and-control-flow) | Functions, scoped locals and bounded progress. Closed alternatives require complete handling | Overloads, defaults, escaping closures, general patterns and recursion beyond admitted tail calls |
| [R01 to R10](../../Experiments/LanguageBreadth/Surface.md#7--records-properties-and-mutation) | Immutable nominal records, validated replacement, explicit writable authority | Receiver demand, private representation, mutable identity and inheritance |
| [C01 to C12](../../Experiments/LanguageBreadth/Surface.md#8--contracts-shapes-and-interfaces) | Shape for structural requirements, interface for declared conformance, distinct false and faulting predicates | Boundary casts, inherited obligations, dispatch coverage and compatibility |
| [G01 to G08](../../Experiments/LanguageBreadth/Surface.md#9--generics-and-extensions) | Bind generic bodies against declared guarantees. Preserve owner and lifetime at each closed use | Forwarding and inference across packages, variance, higher-order constraints and defaults |
| [B01 to B08](../../Experiments/LanguageBreadth/Surface.md#10--collections-iteration-and-ownership) | Ordered values, explicit ownership, scoped access, immutable snapshots and declared equality | Recursive layout traversal, storage budgets, native memory and streaming lifetimes |
| [A01 to A11](../../Experiments/LanguageBreadth/Surface.md#11--failure-effects-and-long-running-applications) | Separate required work, authorization, settlement, success and publication | Host-facing async syntax, cleanup, unknown write outcome and durable state |
| [D01 to D10](../../Experiments/LanguageBreadth/Surface.md#12--tooling-model-and-delivery) | One binding meaning across tools. Distinguish source, model, recording and execution | Deployment coverage, exact live locations, installed support and migration evidence |

## Explicitly open in the inventory

| ID | Decision still owed | Example that should decide it |
| --- | --- | --- |
| S04 | Which identifiers and normalization rules are portable? | Two visually identical names encoded differently across source, diagnostics and a pin |
| N08 | Is an additional file-local scope useful? | Same private spelling in two files of one namespace, then move a declaration |
| V11 | How do we declare a distinct scalar rather than a spelling alias? | Reject an invoice ID passed as a customer ID even when both contain a long |
| E06 | How do Boolean conditions evolve from integer truth? | Compare existing and new project versions on zero, nonzero and a Boolean function |
| R07 | What ownership permits a setter? | Rebind one value while an earlier alias stays live, then contrast a shared update |
| R10 | Do applications need classes with identity? | Express a shared session using records and explicit resources and isolate any missing behavior |
| C12 | Which conversions can fail across module boundaries? | Distinguish unavailable conformance, a false predicate and a predicate that faults |
| G08 | Which additional generic constraints earn language support? | Forward operations through an independently compiled generic consumer with no special-case binding |
| B07 | When must storage placement be visible? | Retain a slice through a pending callback, cancellation and disposal of the owner |
| A07 | Do host calls need explicit async syntax? | Compare a dependency-driven request with a callback that needs explicit lifetime transfer |

Other unresolved choices can sit inside a partially implemented feature.
Examples include [receiver semantics](../design/003-receivers.md), [sharing failures](../design/006-reuse.md)
and [publication of another owner's result](../../LANGUAGE_DESIGN.md#open-question-about-public-results).

## Decisions that span teams

These are review examples for the decisions above. When a feature crosses a
boundary, follow one program through both sides. Record the first place its
meaning or available evidence changes.

| Boundary | What to preserve | A case that exposes drift |
| --- | --- | --- |
| Language and library | Express a collection algorithm with ordinary typed operations. Justify a new primitive by a missing capability and give it portable behavior | [Two typed keys](../../Experiments/LanguageChecks/Modules.md#record-equality-declarations) may share a hash without being equal. An indexed lookup must agree with the declared equality |
| Library and module | Keep private storage private and public types identifiable. A dependency pin fixes a particular version. It grants no access to a host | [Change a supplier caller](../../examples/collections/inventory/bins/supply/README.md) while keeping its libraries. An old approval fails. A stored zero skips the read |
| Model and runtime | Track required work independently of available observations. Enforce call and iteration budgets even when tracing is disabled | A [limited recording](../../Experiments/Editor/DEBUGGING.md#controls-and-limits) cannot authorize replay of missing events. Exhausting an execution budget must remain visible |
| Runtime and host | Distinguish a recoverable value failure from cancellation, a provider failure or exhausted resources | [Recover a failed value](../../Experiments/ExpressionChecks/RecoveryChecks.cs) while another required operand fails in the host. The host failure remains visible |
| Compiler and debugger | A stopped operation needs a verified source occurrence. Preserve lexical caller sites separately from runtime frames | [Two suppliers](../../Experiments/Editor/DEBUGGING.md#follow-two-suppliers) can use the same helper. Losing the evidence must withdraw the location. Moving between stops cannot repeat a request |
| Editor and deployment | Distinguish compiler evaluation, replay and a live execution. State the exact selected program and host | A [live HTTP request](../../Experiments/Editor/DEBUGGING.md#debug-an-incoming-http-request) waits for Continue. [Replaying a scalar](../../Experiments/Editor/DEBUGGING.md#replay-a-price-from-two-editable-files) creates no incoming request |

## What changed since the original research

| Earlier approach or finding | Resolution and remaining boundary |
| --- | --- |
| Whole-call futures or unrestricted forwarding | Expose independent outputs while preserving successful predecessors. The [serial counterexample](../../Experiments/SpecAttest/README.md) blocks an unauthorized write |
| Expand every call into one plan | [Retain helpers or partition](../../Experiments/ScaleChecks/README.md) within verified limits. A per-body limit remains distinct from a source language rule |
| Model a record array as a flat special case | [Named nested families](../../Experiments/LanguageChecks/Modules.md) cross pure module calls. Verify each further boundary with [COMP-03](../specs/composition.md#comp-03-carry-a-finite-family-through-every-layer) |
| Use packed text between frontend stages | Typed handoff (`Experiments/SelfHosting/README.md`) is possible. The evolving frontend must independently establish its own coverage |
| Treat an available result as a complete publication | A [whole record](../../Experiments/LanguageChecks/RecordPublication.md) can expose a fault a projection skips. A host still needs authorization |
| Choose direct C for some applications | Superseded by [0001](0001-compilation.md). Preserve the [parked experiment](../design/008-direct-c.md) |
| Treat device choice as another program target | Keep the deployment fixed. Verify the region, then place the work within a compatible runtime under [0005](0005-placement.md) |
| Use a fast kernel as evidence for the whole language | Separate [matched measurements](../../Benchmarks/README.md), complete applications, host work and experimental paths under [0006](0006-evidence.md) |

## Where to verify a claim

| Question | Primary evidence |
| --- | --- |
| What is the product for? | [North star](../north-star.md), [longer vision and proposed measures](../../NORTH_STAR.md), [priorities](../../ROADMAP.md) |
| What does the current language promise? | [Source reference](../../Experiments/DeveloperPreview/Language.md), [module rules](../../Experiments/LanguageChecks/Modules.md), [compatibility tests](../../Experiments/LanguageChecks/README.md) |
| What did language research propose? | [Language design](../../LANGUAGE_DESIGN.md), [generics research](../../GENERICS_PROGRESS.md), [scaling](../../SCALABILITY.md) |
| What did the model and execution work establish? | [Model objectives](../../Experiments/Computation/ModelBrief.md), [independent representation](../../Experiments/ModelLanguage/README.md), [reference boundaries](../../Experiments/Computation/Boundaries.md), [scheduling checks](../../Experiments/SpecAttest/Scheduling/README.md) |
| What is a library or provider responsible for? | [Library APIs](../../Experiments/DeveloperPreview/Libraries.md), [host contract](../../Experiments/DeveloperPreview/Async.md), [typed interop](../specs/composition.md) |
| What did the tooling and application trials show? | [Workbench](../../Experiments/Editor/Inventory.md), [debugging](../../Experiments/Editor/DEBUGGING.md), [performance and application research](../../GIVE_ROADMAP.md), [proof checks](../../Experiments/TranslationChecks/README.md) |
| What was verified or released? | [Implementation scorecard](../../GIVE_SCORECARD.md), [verification log](../../GIVE_PROGRESS.md), [release checks](../../Experiments/DeveloperPreview/Release.md) |

## Maintain the register

Use the [design process](../design/README.md) for open work. Once a choice
is settled, add the next four-digit ADR with its scope, rationale, alternatives,
consequences, compatibility impact and evidence. Update the affected inventory
rows and link the requirements and tests. If it replaces another choice, link
both directions and preserve the old rationale. A change to an existing version's
observable behavior requires an explicit migration decision. Keep the register
readable without private meeting notes, local paths or discussion links.
