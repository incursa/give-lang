# Give syntax generation pilot

[Design and acceptance checks](../../docs/design/010-syntax-generation.md) ·
[Frontend contract](../../docs/specs/frontend.md) ·
[ADR 0007](../../docs/decisions/0007-frontend.md)

This experiment generates ordinary Give definitions, factories, traversal
and rewriting for a subset of Give documents. Run it explicitly. The compiler,
its build and the [self-hosting fixture](../SelfHosting/README.md) have no
dependency on this directory. The comparisons read the fixture as input.

## Document coverage

- A unit owns a namespace, ordered imports, declarations and an EOF token.
  Each qualified name retains its parts and dots. EOF can own a final line
  comment with no newline.
- Records retain fields and operations in source order. Functions and
  operations retain their signatures and blocks. An omitted visibility or
  type parameter list has no occurrence. A missing token in a damaged
  declaration still occupies its own position.
- Types include names, type applications and array suffixes. Blocks contain
  locals and returns. Expressions include names, integer literals, binary
  arithmetic, groups, calls, member access and indexing.
- Construction separates adjacent words and adjacent generic closing tokens
  that would otherwise form a shift. A binary receiver gets a real group
  before a call, member access or index. Editing mode preserves the supplied
  tokens and gaps, even when the source is incomplete.

## Run the checks

Use Python 3.10+ and an SDK and runtime for .NET 10. Run from the repository
root. The first command builds this host and its project references. The
second reuses those binaries.

```sh
python3 -IB Experiments/SyntaxGeneration/check.py --filter rebuild
python3 -IB Experiments/SyntaxGeneration/check.py --no-build --filter scale
```

On Windows, use `py -3` in place of `python3`. After restoring, use
`--no-restore` to build with existing project assets. Use `--no-build` only
when the host and compiler binaries match the intended sources. Changes to
Give files don't require rebuilding the host.

| Filter | Scope |
| --- | --- |
| `syntax` | Generate both variants. Compile and check the base consumer, malformed inputs, grouping and the reference comparisons. |
| `documents` | Check declarations, record operations, generic types, editor offsets, repairs and invalid documents with the checkout compiler. |
| `frontend` | Run the document checks and compare the independent Give scanner and parser on the same printed inputs. |
| `optional` | Generate both variants. Compile the consumer for the private optional slot and check the omitted-child control. |
| `rebuild` | Run the syntax, frontend and optional consumers in two independent directories. Compare source bytes, diagnostics and results (SG01 to SG05). |
| `scale` | Check distant edits, deep groups, wide argument lists and explicit iteration limits (SG06). |
| `all` | Run the rebuild and then the scale checks. This is the default. |

Pass `--out Experiments/SyntaxGeneration/tmp/review` to keep a run in a
new directory. Without `--out`, the runner cleans up its temporary files.
Inspect `first/generated/Syntax.gv` and `first/generated/Optional.gv` to
review the emitted code. A rebuild also writes the second copy under
`second path`. The logs and `manifest.json` record the checks, selected SDK
and SHA-256 hashes of the inputs, host sources, loaded project assemblies
and outputs. The reference seed is the checkout compiler at
`a64249ede4165a803f6161f09a4a890fef3f9c56`. The runner uses the local
build and never downloads a seed or a generated library.

## How it works

[Schema.gv](Schema.gv) and [DocumentShapes.gv](DocumentShapes.gv) describe
ordered slots. Each slot specifies a token rule or a referenced node family.
A node slot can be required, optional, a sequence or a separated list.
Qualified names and type argument lists require at least one element.
The generated checks enforce the family on each edge, including after edits.
A parameter cannot replace a record field just because both have a type and name.
[Generator.gv](Generator.gv) validates the whole description before emitting
a definition, typed factory and shape check for each kind. Invalid input
returns a diagnostic and an empty source string. [SchemaCases.gv](SchemaCases.gv)
supplies the two inputs and the malformed descriptions.

[Machinery.gv](Machinery.gv) supplies the shared Give source for child access,
visits, printing and rewriting. The emitted functions work on typed values
without interpreting a schema. [Policy.gv](Policy.gv) owns precedence,
associativity, token boundaries and lexical checks. The generated syntax has
no inferred types, resolved symbols or execution permissions.

- A node index points to an earlier immutable row. Use `Build` to insert
  required groups and `Store` for raw editing input with missing tokens or
  skipped text. Each separated list retains its punctuation. A final comma in
  a complete call or parameter list needs a [line break inside the parentheses](../DeveloperPreview/Language.md#multiline-lists).
  A break in a nested argument or a block comment counts. Each stored node
  records whether its subtree contains such a break.
- `Visit` produces a preorder sequence. Parent visit and child ordinal identify
  each occurrence within that snapshot. Token spans exclude trivia. Full
  spans include leading text, skipped text and trailing trivia. All offsets
  are half-open UTF-16 positions derived from the actual text. A missing
  token has zero spelling width. In editing mode, the visitor preserves
  recovery text without inserting spaces.
- `Print` consumes that same sequence. A complete visit checks the shape,
  grouping, spellings and trivia. Binding and executable validity remain
  the compiler's responsibility.
- `Rewrite` takes a root, a path of child ordinals and a replacement.
  Punctuation counts. In `f(x, x)`, the second argument is child 4 and its
  token is at path `[4, 0]`. `RewriteText` changes only the spelling. Both
  operations append the changed ancestors and preserve the earlier snapshot.
  Use a full token replacement to repair missing or skipped input.

## Independent evidence

[check.py](check.py) copies the recorded Give inputs, including the ordinary
[stack library](../../examples/collections/Stack.gv), and starts separate
generator and consumer processes. [Seed.cs](Seed.cs) compiles the source set
with its imports, writes and reopens the model, and executes checked and
prepared entries with no host bindings. The host writes the returned UTF-8
source without editing it.

[Consumer.gv](Consumer.gv) and [Refusals.gv](Refusals.gv) construct examples
and rejection cases. [Oracle.cs](Oracle.cs) spells out the expected children
and computes positions independently. [Reference.cs](Reference.cs) compares
tokens and repairs with the checkout parser. For arithmetic it projects the
observed nodes into the construction API without parsing, compares a separate
hand-built control, and parses the printed expression independently. The
checks compare model bytes and execution, including cases that change value
or overflow if parentheses disappear.

[Documents.gv](Documents.gv) constructs the [frontend example](../../docs/specs/frontend.md#first-delivery).
[DocumentOracle.cs](DocumentOracle.cs) checks every occurrence against a
hand-written tree. [DocumentReference.cs](DocumentReference.cs) projects
the example's simple signatures and single-return bodies into the checkout
construction API without parsing. It separately parses the printed document,
checks token ownership at every UTF-16 offset, asks the compilation for call
bindings and compares the reopened models. The literal edit, field control,
old snapshot and missing member distinguish execution from source fidelity.

[Fixtures.gv](Fixtures.gv) builds the [browser entry](../SelfHosting/WasmCompiler/Browser.gv)
and the [lexer's Token declaration](../SelfHosting/Lexer.gv). The pilot compares
the whole entry and the six-field declaration with the checkout, including the
array of leading trivia. It also builds the original [frontend entry](fixtures/Frontend.gv.txt)
and [Token declaration](fixtures/Token.gv.txt) from the reference seed above.
Those two samples preserve the original nested calls, imports and repair cases.

[FixtureOracle.cs](FixtureOracle.cs) checks the source spellings, an array
parameter, a local, a member chain and a nested generic record example.
It compares a field repair and an unfinished member repair with fresh parses.
[DocumentRefusals.gv](DocumentRefusals.gv) checks bad child families,
punctuation, modifiers and incomplete publication.

[FrontendComparison.cs](FrontendComparison.cs) runs the fixed self-hosting
frontend in a separate compilation. It compares lexical text, trivia, offsets,
postorder reductions, half-open token ranges, direct child counts and failure
locations. The adapter accounts for differences such as a single member-call
reduction where the pilot retains a member and a call. The manifest records
the copied inputs. No fixture sources or packages are rewritten.

[OptionalConsumer.gv](OptionalConsumer.gv) adds an expression before the
identifier in a private Name variant. The two adjacent names test separation.
A deliberately incomplete observation keeps the same printed text and must
fail the sequence comparison. This variation has no language meaning.

[Scale.gv](Scale.gv) uses an explicit stack and an occurrence count derived
from the tree. [Scale.cs](Scale.cs) checks the full visit order and text
against independent walks. Set `--depth` and `--width` to change the workloads.
The runner refuses a one-iteration budget, then runs each case with a fresh
budget. A timed invocation excludes forced collections. A separate invocation
samples live managed bytes before, during and after the walk. The reported
sample maximum includes the host and may miss a transient peak. The process
peak working set is cumulative. These observations are for sizing the pilot.

The visitor and rewriter operate on constructed nodes. The pilot does not
parse arbitrary source or resolve types. The comparison adapter covers the
frontend example and arithmetic controls. It does not establish complete
grammar coverage, recovery parity, target support or readiness to replace
production syntax. Review those boundaries separately before adopting output.
