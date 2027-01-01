# How to split Give development

[Roadmap](../../ROADMAP.md) · [Architecture guide](../README.md) · [Decisions](../decisions/README.md) · [Change instructions](../../AGENTS.md)

Assign one owner to each decision. A work area can have a backlog without
running a bot. Use one coordinator to choose the shared example, resolve
conflicts and review evidence. Start with the smallest set of owners needed
for that example. Keep independent conformance tests separate from the
implementation they check.

## The interfaces between owners

```text
source → lexer and parser ──────────────┐
                                       ▼
generated or constructed syntax → immutable document
                                       │
                       declarations, binding and flow
                                       ▼
             semantic queries over a compilation snapshot
                                       │
                         lowering and verification
                                       ▼
                     verified computational model
                          ├─ CIL → JIT or Native AOT
                          └─ WebAssembly

execution order and demand → eligible work → CPU or GPU placement
```

A compilation may revisit questions when dependencies change. The diagram
shows who supplies an answer. It does not prescribe a fixed sequence of
passes. A saved model must remain usable independently of its source.
Hardware placement operates within a deployment. It cannot add another
compiler target or relax the model's observable behavior.

## Seven core owners

| Area | Owns | First assignment and handoff |
| --- | --- | --- |
| A. Syntax and semantic services | Immutable trees, construction, printer, visitors, occurrence identity, query APIs, snapshots and cache lifetimes. Start in [SyntaxTree](../../Compiler/SyntaxTree.cs) and [SemanticModel](../../Compiler/SemanticModel.cs). | Build and edit the same document without a parser. Make [FE01 and FE02](../specs/frontend.md) pass, including grouping and overflow. Expose B's answers without a second type checker. Keep the [Give generator](../design/010-syntax-generation.md) isolated. |
| B. Lexer, parser and binding | Grammar, recovery, declarations, scope, name resolution, inference, conversions and flow. Start in [Parser](../../Compiler/Parser.cs), [Binder](../../Compiler/Binder.cs) and [Give inference](../../Compiler/GiveGenerics.Inference.cs). | Parse into A's tree. Bind either input using one set of rules. Reproduce [S01 through S07 and S16](../specs/semantic-audit.md) against the assigned revision first. Supply resolved operations and diagnostics to A and C. |
| C. Computational model and lowering | Translation of bound operations, verification, typed model interfaces, proof obligations, model versions and independent readers. Start in [DataCompiler](../../Compiler/DataCompiler.cs) and [Computation](../../Experiments/Computation/). | Lower the two frontend inputs. Verify and reopen the models without source. Add an independently constructed equivalent model and a malformed control. Hand identical verified inputs to D, E and F. |
| D. Demand, parallelism and runtime | Skipping, stable reuse, readiness, cancellation, serial completion, resource conflicts, deterministic failures and quotas. Start in [Runtime](../../Experiments/Runtime/) and [Worker checks](../../Experiments/WorkerChecks/). | Run [X06 to X12](../specs/execution.md) with a single worker and bounded workers. Distinguish work avoided, overlapping provider waits and concurrent CPU work. Tell G which pure regions are safe to place. |
| E. CIL and Native AOT | CIL emission, .NET interop, JIT and Native AOT through the same CIL, deployment requirements, ABI and diagnostics. Start in [CIL](../../Experiments/Library/Cil.md) and [Numeric host](../../Experiments/NumericHost/). | Compile a verified model without source on both routes. Compare values, checked faults and supported shapes. Include a hardware-disabled run with G. Report a missing capability explicitly. |
| F. WebAssembly | Wasm emission, validation, exports, host imports, memory boundaries and portable tests. Start in [NumericWasm](../../Experiments/Library/NumericWasm.cs) and [Wasm checks](../../Experiments/NumericWasmChecks/). | Use the same model and reference answers as E. Check unsupported imports and signatures before publication. Run with a declared host. No silent CIL substitution. |
| G. CPU, GPU and intrinsics | CPU feature detection, SIMD, intrinsic selection, device eligibility, transfer cost, staging, adaptive placement and measurements. Start with [placement](../decisions/0005-placement.md) and [X13 to X18](../specs/execution.md). | Prove the CPU baseline first. Test disabled hardware, device loss and a deliberately wrong result before timing. Compare pure regions with D. E and F own target-specific emission. Device choice never changes the verified program. |

**Two seams need particular care.** A owns how to ask what an expression
means. B owns the answer. For example, only B resolves `Id(Foo(n).Get())`.
A reports the selected symbol and inferred type. C consumes that operation.
A may cache it only with the right dependencies. Likewise D establishes when
a calculation may run. G chooses where eligible work runs. A faster device
cannot authorize a write, retry an effect or bypass a check.

Some files currently span these responsibilities. In `DataCompiler.*` and
`GivePackage.*`, choose one writer for a specific change and agree on the
producer and consumer tests first. Route a common emitter change through
its target owner. Avoid moving large directories just to mirror this table.

## Additional owners as work becomes ready

| Area | Assignment | Boundary |
| --- | --- | --- |
| H. Standard library and types | [Library APIs](../../Experiments/DeveloperPreview/Libraries.md), collections, strings, binary and Unicode operations. Push nested records through real callers. | Submit minimal language gaps to B or C. Keep generic collection policy out of the parser. |
| I. Compiler written in Give | Maintain the independent frontend, corpus, parity checks and [bootstrap evidence](../design/005-bootstrap.md). | Own the Give application. Keep reference compiler changes with A to C. Identify exactly which implementation parsed, bound and emitted each result. |
| J. Editor and delivery | [Editor](../../Experiments/Editor/README.md), CLI, packaging, debug locations and new-developer walkthroughs. | Consume A's queries and C's source associations. Check stale edits, ambiguity and missing evidence. Own the shared launcher and packaging changes once targets agree. |
| K. Independent verification | Cross-target, semantic, proof, regression and failure tests. Start with [composition](../specs/composition.md) and [execution](../specs/execution.md). | Supply hand-authored inputs, expected failures and mutation tests. Report measured, proved, unsupported and untested separately. A successful comparison alone establishes no theorem. |

## Start without blocking the frontend

1. **Set the baseline.** Record the merged or explicitly selected commit,
   outstanding PRs and the checks already passing. Compare it with the latest
   implementation handoff. A roadmap finding may already have a fix in review.
   Reserve one writer per shared file. Use independent branches and worktrees.
2. **Start A, B and K.** A can build the five-shape generator fixture in
   isolation. B can finish the [first delivery](../specs/frontend.md#first-delivery)
   on the current API. K checks parsed, supplied and printed documents,
   input 7 producing 8, the edit producing 9 and the old snapshot still
   producing 8. Reject bad members and forged metadata.
3. **Let C, D, E, F and G work against stable inputs.** C and K can supply
   a small model independently of the parser. D can check two supplier
   requests and ordered writes. E and F can test that model separately.
   G can establish CPU correctness and forced fallback tests. No timing
   run should compete with a build or another benchmark on the same host.
4. **Integrate one complete example.** Compare actual outcomes from the
   frontend through the reopened model and each selected target. Distinguish
   a target refusal from a language error. Ask J to demonstrate the same
   symbol and operation after an edit. Have H and I provide a second domain
   before adopting a general rule.
5. **Review and stop.** Record the exact revision, changed interfaces,
   tests run, failures, untested paths and next owner. Clean up owned jobs.
   Merge reviewed changes in dependency order. Do not infer that work
   is complete from an idle conversation or a green unrelated suite.

## Assignment a coordinator can copy

```text
Read ROADMAP.md, docs/README.md and AGENTS.md at the assigned commit.
Claim one area from docs/work/README.md and one acceptance case.
Report the selected revision, relevant ADRs, files and any overlap first.
Reproduce the current result. Use an independent expected answer.
Implement within the existing contract and test a second domain and a refusal.
For a new rule or deviation, send the minimal example, options, compatibility
cost and recommendation to the designated architecture reviewer for a decision.
Keep unrelated changes out of the PR. State which checks ran and which did not.
Leave a signed commit, PR link, remaining risks and a handoff for the next owner.
```

Only the coordinator changes cross-area priorities. The maintainer decides
disputed product direction. A benchmark, compiler workaround or private
prototype cannot implicitly change an accepted rule.
