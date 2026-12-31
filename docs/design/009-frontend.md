# Build, inspect and compile the same Give program

## Status

Adopted

## Area

[ADR 0007](../decisions/0007-frontend.md) settles the frontend contract.
The first implementation is [P0](../../ROADMAP.md#now). It affects
[source editing](../../Experiments/LanguageBreadth/Surface.md#1--source-and-everyday-editing),
[names](../../Experiments/LanguageBreadth/Surface.md#2--names-scope-and-packaging),
[expressions](../../Experiments/LanguageBreadth/Surface.md#4--expressions-operators-and-conversions),
[control flow](../../Experiments/LanguageBreadth/Surface.md#6--functions-members-and-control-flow),
[generics](../../Experiments/LanguageBreadth/Surface.md#9--generics-and-extensions)
and [developer tools](../../Experiments/LanguageBreadth/Surface.md#12--tooling-model-and-delivery).

## Problem and evidence

A tool should be able to construct a Give program, show it to its author,
query the meaning of an expression and compile the exact tree it built.
The [compiler written in Give](005-bootstrap.md) needs that same boundary.

- [SyntaxTree](../../Compiler/SyntaxTree.cs) retains the original token stream.
  `ToFullString()` walks those tokens. [GiveUnit](../../Compiler/GiveUnit.cs)
  carries header and visibility information separately from the public root.
  Replaying the input cannot establish that a new root prints correctly.
- [SemanticModel](../../Compiler/SemanticModel.cs) has single-tree symbol
  queries. [Give binding](../../Compiler/DataCompiler.Give.cs) and
  [packages](../../Compiler/GivePackage.cs) have additional context.
  [Generic inference](../../Compiler/GiveGenerics.Inference.cs) tries to
  recover types separately. In the [audit](../specs/semantic-audit.md),
  19 of 22 deliberately selected pairs first diverged at binding.
- The [editor's rename path](../../Experiments/Editor/server/GiveEditing.cs)
  checks declaration identity and rebinds a candidate edit for a restricted
  set of locals. Extend that discipline across the compilation.

## Direction and options

Keep a full-fidelity syntax tree per document and a shared semantic model
per compilation, queryable by document and occurrence. The semantic view
can use tables, a bound tree, a graph or a combination. A syntax tree has
parents and children. Symbols can have many references, a generic body can
have several substitutions and loop flow can have cycles.

Take the separation of [compiler services](https://learn.microsoft.com/en-us/dotnet/csharp/roslyn-sdk/compiler-api-model),
[immutable syntax](https://learn.microsoft.com/en-us/dotnet/csharp/roslyn-sdk/work-with-syntax)
and [tree construction](https://learn.microsoft.com/en-us/dotnet/csharp/roslyn-sdk/get-started/syntax-transformation)
from Roslyn. Give adds demand, parallel readiness, checked evaluation and
proof obligations. Its frontend must remain usable from Give itself.
The [Roslyn study](../research/roslyn.md) records source references, a
grouping counterexample and allocation measurements. Try [generating the
mechanical parts in Give](010-syntax-generation.md) separately from binding.

| Option | Consequence |
| --- | --- |
| Generate text first and always reparse | Easy to prototype. Cannot show that the compiler consumed a supplied tree. Tools must reconstruct locations and intent. |
| Attach a single resolved type and symbol directly to each syntax node | Easy lookup. Reusing syntax in another document, expected type or closed generic could silently reuse the wrong answer. |
| Immutable syntax with context-aware semantic queries | Chosen. Allows sharing and independent consumers. Requires correct dependency tracking and snapshot lifetimes. |

### How a pass learns more

Consider `Id(Foo(n).Get())` where `Get` returns `int`. Collect the
declarations of `Foo`, `Get` and `Id<T>`. Resolve the receiver and the
member in scope. If its result was pending, the result now permits `T = int`.
Record that substitution and the result of the call. Lowering, hover and
signature help consume the same decision. None needs to execute `Get`.

Change only the imported signature to return `long`. An unchanged caller
may now need `T = long` and a conversion diagnostic at an `int` return.
Revisit affected uses and their dependants. Conversely, a body-only change
can preserve the type while invalidating a constant computed from that body.
Track which fact each consumer actually used.

### What could Give explain beyond the source tree?

These are candidate tools, separate from the accepted frontend contract.
Give already has a distinct computational model. That gives us a place to
connect author intent, compiler decisions and execution observations.

- **Explain a value.** Follow one source occurrence to its symbol,
  substitutions and implicit operations, then to plan dependencies, guards,
  proofs, required completion and permitted effects. Allow one occurrence
  to produce multiple operations and multiple uses to share one calculation.
  Explain which dependency permits overlap and which one orders a write.
  This static query cannot call a supplier or execute a skipped branch.
- **Compare two edits.** Show what changed in meaning even when the result
  and inferred type stayed the same. Start with the [inventory
  supplier](../../examples/collections/inventory/bins/supply/README.md).
  As a new control, set the approved row for bin 2 to zero. Without delivery,
  the caller should need one supplier lookup. With a zero-length delivery,
  the same input should return zero locally. Reapprove each binding.
  Both answers are zero. Only one used the provider.
- **Separate a possible schedule from a recorded run.** Say when a
  computation was eligible for reuse or parallel execution. Say what
  actually ran, on which worker or device, only with matching observations.
  A missing event in a clipped recording proves nothing. Compare two
  independent requests, one shared result and two ordered writes.
- **Test a generated edit before applying it.** A tool can replace a
  typed hole with a candidate subtree, rebind in context and show changes
  to constraints, checked arithmetic, demand and permission requirements.
  A new provider request or a newly demanded fault is a meaningful change
  even when the new expression still produces the same `T`.

Keep the link from occurrence to operation to model step as optional,
versioned evidence. Attach a runtime visit only with an exact model,
session and occurrence match. Show unresolved, ambiguous, stale or
incomplete evidence explicitly. Deleting the evidence must leave a
standalone executable model with the same results and obligations.

## Trade-offs

Start with an observable reference path. Compare an eager implementation
with on-demand queries, shared immutable subtrees and dependency-based
invalidation before committing to a representation. Test a cold build,
repeated queries, a local edit, an imported signature edit and release
of old snapshots. Record elapsed work, allocations, retained memory and
diagnostic parity separately. A cache can be evicted. A second set of
typing rules would reintroduce the discrepancy.

## Open questions

Which minimal construction and semantic query APIs should be available
first in Give and .NET? Which data benefits from structural sharing?
How should generated documents retain optional origins after text edits?
A portable serialization for source trees needs a separate case and review.

## Graduation criteria

Start with [the paired tree and type check](../specs/frontend.md#first-delivery).
Then run the [full acceptance matrix](../specs/frontend.md#acceptance-matrix)
and [semantic comparisons](../specs/semantic-probes.md). Record separate
evidence for the parser, binder, lowering, tool and target used. Keep the
self-hosting comparison independent.
