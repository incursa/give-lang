# Compose producers and nested collections

## Status

Adopted

## Problem

Rules for each spelling of a value grow with both the number of producers and
the number of consumers. A dedicated representation for each nesting depth
has the same defect. A working Boolean sample can conceal both problems.

## Decision

[ADR 0002](../decisions/0002-values.md#how-expressions-compose) applies to every
type. Adoption settles the language rule. It leaves implementation coverage
and the choice of representation open.

Use the [value rule](../decisions/0002-values.md) once per ordinary expression.
Carry the resolved type, conversion, owner, lifetime, requirements, potential
effects and source origin into lowering. Consumers add their real obligations.
Keep optimized implementations behind the same contract.

For finite nested data, walk the resolved type graph. Resolve children before
a parent needs their representation. Distinguish a cycle on the active path from
a shared child already resolved elsewhere. Include the declaring owner and closed
arguments in identity. Keep per-occurrence guards, lengths and checks distinct.
Bound the walk and diagnose the actual failing path. Reuse the description for
validation, lowering, signatures, host binding and editor queries.

There is already a recursive [layout resolver](../../Compiler/DataCompiler.Arrays.cs)
and a [bounded record reader](../../Experiments/Computation/RecordLayout.cs).
Audit the next consumer of each result before adding another representation.
The [module profiles](../../Experiments/LanguageChecks/Modules.md)
admit specific public families. Requiring direct imports, using private columns
and supporting a typed component are different questions.

## Options and costs

- Extend special cases. A short fix can leave the next producer, owner or depth broken.
- Normalize typed structure once and give consumers a shared traversal contract.
  This exposes disagreements earlier but requires compatibility checks at each boundary.
- Change a representation only after identifying a concrete obligation the current
  one cannot encode. Preserve older bytes and reject incompatible interpretations.

## Where composition has failed

The same symptom can originate at different stages. Keep the smallest
counterexample for each stage.

| Observation | First boundary | What to check |
| --- | --- | --- |
| A generic loop accepts `xs` but rejects `(xs)` while a concrete loop accepts both | [Generic source classification](../../Compiler/GiveGenerics.Foreach.cs) precedes [type inference](../../Compiler/GiveGenericOperations.cs) | Compare [grouped sources](../specs/composition.md#generic-iteration-control). Prove source stability and element type independently |
| A named record containing `int[]` could not be an array element | The original column layout in revision `2148299` only accepted scalar leaves. Even counting an empty array of that record failed with `GV2087` | Keep the [finite Bag example](../../Experiments/ArrayChecks/Program.cs) separate from cyclic layouts. Check independent child lengths and validators in the [recursive layout resolver](../../Compiler/DataCompiler.Arrays.cs) |
| A generated access chain worked through locals but failed as one expression | The [parser](../../Compiler/Parser.cs) counted postfix operations against a syntax budget before type checking | Compare [both spellings of the same path](../../Experiments/ArrayChecks/CollectionLimits.cs). Vary identity calls on one shallow record separately from [nested array depth](../../Experiments/ArrayChecks/Components.md#nesting-and-width-limits) |
| A Give projection can work when exporting the whole value fails | The component reader (`Experiments/MapExecution/ComponentType.cs`) counts each record and array separately. Public ownership and visibility are checked at the [module boundary](../../Experiments/LanguageChecks/Modules.md) | Report the exact unsupported boundary, field path and limit. Do not generalize a host refusal to the source type |

The [type parser](../../Compiler/Parser.Generics.cs) also recognizes a single
array suffix. Direct `T[][]` syntax, a finite chain of named records and arrays,
and a cycle in the type graph need separate controls. Passing one tells us
nothing about the other two.

## Implementation questions

Where is owner information lost? Which stages traverse every child when the caller
needs only a length? What limits apply to logical size, physical storage, field count,
collection depth and imported type visibility? Can a generic user collection substitute
for a built-in container without a compiler spelling check?

## Graduation criteria

Use the [composition matrix](../specs/composition.md). Show the first failing
boundary and a second domain, with no workaround in the application. Coverage
must scale by a parameter. A ten-level fixture alone cannot settle this question.
