# ADR 0002. Compose values by type and obligation

**Accepted design rule.** Existing profiles have gaps. [Scope and alternatives](../design/001-architecture.md)

## Decision

**For any type `T`, every expression that supplies a compatible `T` is admissible
in every ordinary value position requiring `T`.** This includes a user's `Foo`,
a closed generic type, a collection and the result of any chain of operations.
Boolean and integer examples are test cases for this universal rule.

Bind each occurrence under its expected type and scope. Resolve conversions,
overloads and generic arguments using the ordinary rules. A consumer checks
the resulting type and applicable obligations. It cannot demand that a value
came from a local, literal, field, call or particular sequence of operations.
Two expressions of the same type can have different values, costs, effects and
failures. Admissibility gives no permission to substitute one execution for another.

## How expressions compose

The syntax tree preserves spelling, grouping, precedence and locations. At the
semantic boundary each bound expression has a result type. Each next operation
uses that result as its operand or receiver. Keep the underlying dependencies,
identity, guards and locations available for evaluation, diagnostics and proof.
An implementation may bind and lower together if it preserves this contract
and exposes the [same semantic answers](0007-frontend.md) to later consumers.

For example, suppose `order.lines` has type `Line[]`, each `Line` exposes
`parts` of type `Part[]`, and `Part.Get()` returns a user-defined `Foo`.

| Expression | Result available to the next operation |
| --- | --- |
| `order.lines[i]` | `Line` |
| `order.lines[i].parts` | `Part[]` |
| `order.lines[i].parts[j]` | `Part` |
| `order.lines[i].parts[j].Get()` | `Foo` |
| `Use(order.lines[i].parts[j].Get())` | The declared result of `Use(Foo)` |

The next member lookup on a `Foo` uses the same rules whether it follows
`Get()`, a parameter, a grouped expression or another index. No temporary
local is required. No prior lookup consumes the right to perform another one.
Redundant grouping preserves meaning. Grouping that changes the arithmetic
tree can change checked intermediate results and must be respected.

## Additional obligations

A position may genuinely require more. A write needs a writable location, a borrowed
view a sufficient lifetime, a build constant a closed pure expression, a call a
compatible operation, and an effect a permitted resource. Name that requirement in
the diagnostic. A valid expression can still be unsupported by a particular exporter.

| Contract chosen by the author | What must match |
| --- | --- |
| Concrete record | Declaring identity, applied type arguments and required construction checks |
| Shape | Required accessible structure and operations, including refinements |
| Interface | Explicit conformance and promised behavior |
| Generic parameter | The guarantees of the declared constraints, rechecked for the bound arguments |
| Closed alternative | Declared case identity, payload type and exhaustive handling at the match |

A nominal domain value never becomes interchangeable with a lookalike by sharing
a representation. Keep equality and indexing policies explicit. Hash collisions
cannot establish equality. Aliases preserve identity. Conversions that narrow
values must check range. Preserve the stated integer width and arithmetic mode at
each intermediate step. Wrapping must be explicit in new checked code.

## Nested values

Apply the same admissibility rule at each field, array element and alternative.
An immutable update preserves earlier observable versions. A private representation
may reuse unobserved storage when earlier versions, aliases and pending consumers
remain correct. A borrowed leaf cannot escape inside an owned wrapper.

A collection's independent length, element identity and validators travel with
its type across calls. Resolve names at their declaring owner. Reusing a layout
does not reuse an invocation or prove a value valid. Preserve field demand,
including mandatory checks. A whole-value boundary settles all required fields
before exposing any result.

Finite nesting does not require recursive types. Reject a cycle in an unsupported
layout and distinguish it from a valid finite layout that exceeds an explicit
budget. A new nesting depth is a regression case, never a new language feature.

## Calls and cycles

Resolve a call against a declaration and its signature even when the callee is
the current function or a mutual dependency. The call has the declared result
type. Binding it must not require expanding the callee until a leaf is reached.
Analyze cycles separately for progress, effects, stack safety and execution
budgets. A profile may reject a cycle it cannot execute safely. Explain that
restriction at the call. This rule does not authorize unrestricted recursion
or a record with an infinite inline representation.

## Compilation scale

The grammar determines syntax. Build a tree for valid input and recover
locally on malformed input. Resolve names, types and obligations on that tree.
Then check the executable program, model and selected deployment. A later
stage's limitation cannot retroactively make an expression a syntax error.

Do not define language limits by counting operators, parentheses, fields,
parameters, declarations, lookups or generated activities. An ordinary local
build may take more time for a larger valid program. Remove accidental cutoffs
with stack-safe traversal, shared results and scalable representations. Keep
cancellation, bounded recovery on malformed input and explicit resource policies
for constrained hosts. Report the exhausted resource and stage separately from
language diagnostics. Never silently truncate a tree, result or diagnostic span.

An existing format may bound a body. Preserve its reader and verify each body.
Retain calls, partition safely or use a compatible representation for larger
programs. An optimizer reaching its search budget must leave a correct ordinary
path. Never require the author to add a temporary, artificial loop or extra
module to make the compiler accept a well-typed calculation. See the
[scale checks](../specs/composition.md#source-size-and-representation).

Entry packages, catalogs and standalone computation documents use the host's
storage and representation limits. This replaces fixed counts for public entries,
definitions, catalog segments, body activities and operands, and the fixed
package and catalog byte budgets. Hosts can still request smaller budgets.
Check encoded counts against available data before allocating. Verify every
body, including unreachable ones. Keep 256 activities as a partition target.
When a cut would change demand or ordering, retain the wider body. Older
readers may reject larger artifacts. See the [package checks](../../Experiments/ScaleChecks/Program.cs).

## Consequences

A syntax-specific fix leaves a cross-product of bugs. Share binding and type
traversal across consumers. Keep module visibility, layout limits and host
representability as separately testable checks. Preserve existing artifact
semantics while resolving the [member demand question](../design/003-receivers.md).

[Composition tests](../specs/composition.md) · [Type design](../../LANGUAGE_DESIGN.md#approved-type-system-direction) · [Value contracts](../../Experiments/LanguageChecks/Contracts.md) · [Module rules](../../Experiments/LanguageChecks/Modules.md) · [Immutable storage](../../Experiments/LinearColumnChecks/README.md)
