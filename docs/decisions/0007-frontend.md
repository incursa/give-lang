# ADR 0007. Make syntax and semantics first-class compiler inputs

**Accepted architecture. Implementation is P0.** [Design and alternatives](../design/009-frontend.md) · [Acceptance checks](../specs/frontend.md)

## Decision

Give accepts a program as text or as a constructed syntax tree. Both use
the same semantic analysis. Lowering consumes its decisions to produce the
verified computational model. This defines the inside of stage one of
[ADR 0001](0001-compilation.md). The model remains the independent input
to stage two. No target needs a syntax tree or a running language server.

```text
Source text  ⇄  full-fidelity syntax tree  ←  programmatic construction
                         │
          project, declarations and dependencies
                         ▼
             semantic model for this compilation
                         │  lowering with source associations
                         ▼
              verified computational model
                         │  selected target
                         ├─ CIL
                         ├─ CIL → .NET Native AOT
                         └─ WebAssembly
```

## Syntax belongs to the author

A document is an immutable, navigable tree. Include its namespace, imports,
visibility, declarations, blocks, expressions, tokens, comments, whitespace
and recovery information. Parsing malformed text still supplies an editable
tree with precise diagnostics. Resolve meaning in the compilation. Where
syntax is ambiguous, preserve enough information to resolve it in context.

Support constructing, replacing, visiting, printing and compiling nodes.
A complete tree can originate in a tool, another frontend or a person using
a builder. The compiler derives positions and validates structure. It must
accept a well-formed tree without first printing and parsing it. A producer
cannot assert a type, visibility, host permission or proof by setting metadata.

Unchanged parsed text must round-trip exactly, including line endings and
skipped text. For constructed or changed syntax, print legal Give preserving
the represented grouping, escaping and meaning. Keep formatting optional.
The tree is authoritative. Its token stream, locations and printed source
must agree after edits. This rule does not require reconstructing original
Give source from an optimized computation.

Make required grouping and token boundaries part of the constructed tree
before publishing positions. Whitespace formatting cannot recover a missing
pair of parentheses. A syntactically valid reparse can change a value
without reporting an error. Compare [direct compilation and
printed source](../specs/frontend.md#construction-and-printing) independently.

Share immutable structure freely. Identify a use by its occurrence within a
document snapshot. Reusing a child under two parents creates two occurrences.
Generated factories and visitors follow the same rules as hand-written ones.
Their description of syntax cannot grant semantic or execution authority.

## Meaning belongs to the compilation

A compilation binds its document snapshots together with explicit project
options, dependencies and versions. Expose a semantic view for each document
within it. A caller can ask which declaration an occurrence denotes, its
type before and after conversion, the selected operation, substitutions,
scope, applicable obligations and diagnostics. Retain references across
files. Preserve incomplete or ambiguous results as such for editor queries.

One binding decision serves checking, inference, lowering and tooling.
Apply [ADR 0002](0002-values.md) through nested applications, arrays,
fields, calls and indexers. Resolve type arguments by identity and structure,
including the declaring owner. Check open bodies against their constraints.
Do not require a producer list for each consumer.

Use ordinary block binding for functions, conditionals and loops. The
enclosing construct supplies its scope, control-flow edges and obligations.
A loop adds iteration bindings, back edges, progress and exit rules. A
conditional adds guarded paths and joins. The same statement retains its
typing rules in each legal context. A `break` still needs a valid destination.
Grouping a value cannot change its identity or remove a required check.

## Passes share what they learn

Specify the facts each analysis needs and supplies. The pass count and order
may vary with the dependencies. An implementation can fuse work, bind on
demand or revisit an earlier question as new information becomes available.

- Collect declarations and signatures so forward references can resolve.
  Track dependencies on imports, enclosing scope, expected type, generic
  arguments and flow state where relevant. A node or source offset alone
  cannot identify a semantic answer.
- Make established facts available to every later consumer in the same
  context. Inference, optimization and editor features must not independently
  guess an answer from spelling. Keep distinct occurrences and evaluations
  separate even when they share a type or syntax node.
- Distinguish a pending dependency from an invalid or ambiguous answer.
  Revisit affected questions when evidence changes. For cycles, converge
  under the rules of the analysis or report the unresolved obligation.
  Never publish provisional results as settled. Preserve cancellation and
  explicit resource exhaustion. Query order must not affect the answer.
- Edits create a new snapshot. Reuse facts only while their dependencies
  remain valid. Make a fresh analysis the reference for incremental results.
  Preserve the prior snapshot for its existing readers. The implementation
  may release or reconstruct cached data under memory pressure.
- Separate the lifetime of a document, its semantic view and an individual
  request. Reuse an available result for repeated questions in that view.
  Closing a request must allow unneeded cached data to be released. Retain
  edit history where available and use a fresh analysis when reuse is unsafe.
- Looking up a fact cannot invoke a provider, force an unused branch or
  duplicate required [build evaluation](0004-verification.md). Keep demand,
  failure order, lifetime, resource order and [execution permissions](0003-execution.md)
  intact. A verifier still checks an independently supplied model at its boundary.

## Consequences

Rename follows a symbol through the selected editable project, previews
edits and checks the resulting bindings for collisions. Debugging follows
verified source occurrences through expansion and optimization. Generated
code can have a real generated document. Leave unavailable origins unmapped.

This refines ADRs 0001 and 0002 and preserves their contracts. It adds no new
target, public file format, syntax feature or authorization. Existing pins
retain their verification rules. A change to persisted identities or
compatibility requires its own migration decision. API names, storage layout,
cache policy and the use of a separate internal bound tree remain open.
The [implementation study](../research/roslyn.md) motivates these choices.
The [Give generator](../design/010-syntax-generation.md) is an independent
experiment. Its adoption requires separate evidence.
