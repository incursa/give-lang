# Give theorem syntax

Run `dotnet run -c Release --project Experiments/TheoremSyntax` from the repository root.

The Give parser recognizes `theorem Name(typed parameters) proves expression`.
The braces contain zero or more `requires expression;` clauses, optional
`by expression;` steps and optionally a final `rewrite forward;`. The syntax
tree retains the direction token. All expressions use ordinary Give syntax
and its existing nesting and size limits. The words remain legal names in
ordinary code. A result type named `theorem` still introduces a function when
the parameter list is followed by a function body.

The checks cover the declaration tape, original UTF-16 offsets, cursor
navigation, edits and error recovery. The namespaced fixture uses private
declarations to exercise visibility stripping independently of export handling.
When no step is given, the [binder](../LibraryProofChecks/README.md) must
infer an explicit checked derivation. The checks include inline callbacks,
grouping and malformed clauses. Parsing alone grants no rewrite.
