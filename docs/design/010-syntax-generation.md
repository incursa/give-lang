# Generate Give syntax infrastructure in Give

## Status

Ready to Spec

## Area

[Frontend contract](../decisions/0007-frontend.md) · [Compiler written in Give](005-bootstrap.md) · [Roslyn findings](../research/roslyn.md) · [Source editing](../../Experiments/LanguageBreadth/Surface.md#1--source-and-everyday-editing)

## Problem/Opportunity

Adding a node by hand can leave [syntax definitions](../../Compiler/Syntax.cs),
[child traversal](../../Compiler/SyntaxNavigation.cs), construction and
rewriting out of step. A missed child can silently disappear from a rename,
diagnostic or print operation. The same problem will recur in the Give frontend
if every consumer keeps a list of cases.

Use Give itself to turn one small description of syntax into ordinary,
reviewable Give code. This exercises typed collections, validation and text
construction on real compiler work. It can start independently of parser
and semantic model changes.

## Direction & Options

First prove the generator outside the production build. Keep the existing
parser, public construction API and independent self-hosting frontend in
their current owners' hands. They can continue using hand-written nodes.
Use the current compiler as a recorded seed. The pilot owns its input,
generator, generated test program and expected results in an isolated
directory. No shared generated paths, build hooks or new package format.

### First independent task

The [pilot](../../Experiments/SyntaxGeneration/README.md) implements the
expression shapes below and a subset of complete documents. Its
[independent checks](../../Experiments/SyntaxGeneration/DocumentReference.cs)
construct a document from the traversal and parse the printed text separately.
For input 7, the method gives 8, the edited method gives 9 and a field read
gives 7. The original tree must still give 8. A missing method must report
GV2011 on its name. Compare the reopened models and resolved calls as well
as the values.

The [browser consumer](../../Experiments/BrowserSyntax/README.md) takes
editor actions and sends the printed source to the compiler. Check the
source spans and the next edit after a refusal. This path exercises the
printer and source map. The constructed tree check above also tests the
binder directly.

Start with a fixed, typed description in Give. The following table defines
the inputs. Names illustrate roles and carry no public API commitment.
Slots appear in source order. Each token retains its spelling and trivia.

| Kind in the expression family | Required slots |
| --- | --- |
| Name | Identifier token |
| Integer | Integer literal token |
| Binary | Left expression, operator token chosen from `+`, `-`, `*`, right expression |
| Group | Open parenthesis, expression, close parenthesis |
| Call | Expression for callee, open parenthesis, zero or more expressions separated by comma tokens, close parenthesis |

1. Make a Give function accept this description as data. Validate unique
   kinds and slot names, referenced families, token choices and cardinality.
   Reject bad input before writing output. A host may supply files and run
   commands. All structural decisions and code generation belong in Give.
2. Emit ordinary Give definitions, factories, ordered child access, a
   visitor and an immutable rewriter. Generate the mechanical traversal
   used by the printer. Preserve separators, missing tokens and recovery
   data independently of the validity of a complete constructed program.
3. Compile the generated source with the seed in a separate invocation.
   A hand-written consumer builds, rewrites and visits examples. Compare
   against hand-written expected shapes and token sequences. Keep the
   expected answers independent of both generator and output.
4. Rebuild from the recorded inputs under a second path. Compare generated
   bytes, diagnostics and behavior. Then add a single optional slot to a
   private test schema. Verify absence and presence through every consumer.
   This mutation is a generator check, with no change to Give syntax.
5. At a normal frontend checkpoint, compare one generated family with the
   stable construction and printing contracts [FE01 and FE02](../specs/frontend.md#acceptance-matrix).
   Map to that interface only after the comparison. Keep a working seed and
   remove the adapter if the pilot fails. No production replacement follows
   solely from successful generation.

### Rules the generator cannot infer

Shape describes children, never the selected operator, inferred type,
visibility, effects, proof status or evaluation order. Use the normal
compilation service for those facts. Keep operator precedence, associativity
and token-boundary rules in an explicit syntax policy shared by construction
and printing. A typed expression hole can constrain structure. Its expected
type is checked by the binder in the destination context.

The same immutable expression can occupy two slots. Rewriting just the
second slot must leave the first occurrence and the previous tree intact.
Use occurrence paths for edits. Never use structural equality to merge
calls, transfer permissions or attach a debug stop to a different call.

## Trade-offs

Hand-written nodes give a simple independent baseline. A generator can keep
operations complete as the vocabulary grows, at the cost of maintaining a
description and a reproducible seed. A runtime interpreter for that description
would add a dependency to every consumer. Prefer generated ordinary source
for the pilot. Compare memory, traversal, edit costs and output size before
choosing a compact layout. Keep a hand-written consumer as an independent test.

## Open Questions

Which representation works well in Give for a heterogeneous tree, including
large separated lists and malformed input? Can the same description serve
a .NET adapter without letting that adapter define the language? Should
release archives carry generated sources, a seed, or both? Decide only after
testing a clean rebuild without an installed newer generator.

## Graduation Criteria

| ID | Independent check |
| --- | --- |
| SG01 | Two clean output locations, one recorded seed and description, byte-identical output. The seed builds and runs the consumer without a preinstalled generated library. |
| SG02 | Visit `f()` and `f(x, x)` in lexical order. Replace only the second `x`. Check punctuation, distinct spans, old tree, comments, mixed endings and non-BMP text. |
| SG03 | Construct `(2 + 3) * 4` and `2147483647 + (1 - 1)`. Compare direct and printed grouping to the independent [printing checks](../specs/frontend.md#construction-and-printing). Report structural and executable comparisons separately. |
| SG04 | Preserve an incomplete call with a missing close token for editing. Reject an invalid child or separator in a complete tree. A duplicate kind or unknown slot reference produces no partial output. |
| SG05 | Add the optional slot. Check construction, visit, rewrite and print for both forms. A deliberately omitted child must fail the independent sequence comparison. |
| SG06 | Exercise a deep chain and a wide argument list. Compare to hand-written traversal. Record time, peak live memory and explicit resource exhaustion. No fixed syntax depth follows from a storage shortcut. |

Publish the seed, exact inputs, differences, outstanding host responsibilities
and failing cases for review. Passing this pilot establishes generated syntax
infrastructure. A self-hosting compiler still has to meet the separate
[bootstrap checks](005-bootstrap.md).
