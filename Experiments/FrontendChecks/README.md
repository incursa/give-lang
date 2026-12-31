# Give syntax and semantic services

This console project exercises the [frontend contract](../../docs/specs/frontend.md) against the working compiler.
It links the original constructed-program checks and selected navigation, recovery and binding tests.
See [ADR 0007](../../docs/decisions/0007-frontend.md) for ownership and
[Roslyn observations](../../docs/research/roslyn.md) for the comparison method.

## Run focused checks

Run these from the repository root with the .NET 10 targeting pack and runtime available.
Restore this project once if its assets are missing.

```powershell
dotnet build Experiments/FrontendChecks -c Release --no-restore -m:1 -nr:false
dotnet Experiments/FrontendChecks/bin/Release/net10.0/FrontendChecks.dll --filter baseline,lowering,construction,editing,incremental,semantics,packages,regression,recovery
dotnet Experiments/FrontendChecks/bin/Release/net10.0/FrontendChecks.dll --allocations
```

Select one group or a comma-separated subset. Unknown groups fail the run.
Use `--filter lowering` to compare parsed and constructed programs with hand-built plans.
The checks reopen JSON, model text and compact bytes under the owned profile and run
checked and prepared entries. They cover receiver demand, field projection, overflow,
cross-file fault locations and invalid models. Source locations belong to the live
compilation. Reopened models reproduce the result or failure without source.
Use `--filter packages` to isolate source and pinned dependencies, per-file headers,
Console imports, theorem navigation and refusal cases.
The allocation probe warms each case and reports two batches of 32 requests on the current thread.
It compares a range edit, full replacement and fresh parse of the same final document.
It also compares a held view, repeated lookup and rebuilding released indexes on one compilation.
The numbers exclude initial layout capture and binding. They don't measure elapsed time or live memory.

## Work with snapshots

```csharp
using Monad.Compiler;
using static Monad.Compiler.GiveSyntax;

var sum = new Binary(new Name("n"), TokenKind.Plus, new Number(1));
var result = new Binary(sum, TokenKind.Star, new Number(4));
var main = new Function("int", "main", [new("int", "n")], result, Visibility: Access.Public);
var tree = new Document("Demo", [main]) { LeadingTrivia = "// demo\r\n" }.ToSyntaxTree("Demo.gv");
var first = new GiveCompilation([tree]);
var one = tree.RootOccurrence.DescendantsAndSelf()
    .Single(site => site.Node is IntegerSyntax { Number.Text: "1" });
var edited = tree.ReplaceExpression(one, new Number(2));
var second = new GiveCompilation([edited], previous: first);
var view = second.GetSemanticModel(edited);
```

- A detached document has no source offsets or semantic authority. The writer adds separators and grouping.
  Leading trivia on documents, declarations, parameters and expressions is additional text.
  A line comment needs an ending before another token. Document trailing trivia may end in a line comment.
- `Document.RewriteExpressions` visits children first and rebuilds only changed paths.
  Each use of a shared child gets a separate visit. Returning the original preserves its identity.
- A `SyntaxOccurrence` identifies a path in one snapshot. `FindOccurrence` selects the innermost node.
  A positioned expression edit keeps leading trivia and replaces the selected subtree.
  `SyntaxTree.RewriteExpressions` visits parents first and skips descendants of replacements.
  On constructed input the result stays constructed and goes directly to the binder.
- `SyntaxVisitor` walks nodes and the lexical tape, including recovered input, missing tokens and EOF.
  `SyntaxRewriter` applies expression changes first. Changing a token or trivia spelling produces
  a parsed snapshot and must preserve token kinds and boundaries. Use `WithChanges` for free text or repairs.
- A range edit strictly inside an ordinary direct-return function can reuse other functions
  in a clean scoped Give file. The first eligible edit captures function syntax with relative positions.
  Unchanged parts can be shared even when absolute UTF-16 positions move. Headers, unsupported declarations,
  malformed input and full replacements use the full parser. `IsIncrementallyIdenticalTo` reports
  syntax sharing only. Always obtain a new occurrence and query the destination compilation.
- `GivePackage.SourceTree(path)` returns the editable file's snapshot for a unique path.
  Its namespace and imports come from that file, in source order. A sibling's imports stay
  on the sibling, and `Give.Console` stays visible even after Console binding consumes it.
  Keep the package for contextual queries. When a package is built from text, a generic call
  can depend on declarations in other files. The snapshot preserves the parsed call without
  carrying the package's binding environment into standalone queries.
  Text edits produce a fresh standalone parse. Bind the edited source with the intended
  dependencies before using its semantic answers.
- Give views use existing package facts. Check `HasBinding` and compilation diagnostics before relying
  on a result. A missing answer can also mean that a node belongs to another snapshot.
  Changing a dependency requires a new compilation even if the caller is unchanged.
  `ReleaseSemanticModels` drops cached indexes together. Held views remain readable.
  `SemanticModel.Create` and `SemanticModel.Release` are the separate single-tree binding path.
