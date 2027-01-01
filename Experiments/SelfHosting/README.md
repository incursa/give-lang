# A typed module test using the Give frontend

[Frontend.gv](Frontend.gv) accepts one source string. `Frontend.Lex` returns
the lossless token stream and lexical diagnostics. `Frontend.main` runs
the same scanner and builds a syntax tree. Give chooses whether to rescan
a damaged interpolation. The host calls one entry with the original text.

This checkout keeps a fixed sample of the frontend to test language
capabilities. The [self-hosting project](../../GIVE_ROADMAP.md#self-hosting)
owns ongoing parser and binder work. The existing compiler still builds the
sample. This parser handles a subset of the grammar and has its own error
reports. It doesn't bind, optimize or emit code.

## Run a small program through the frontend

From the checkout with the .NET 10 SDK, build the frontend once and give it
three requests. The last input deliberately omits an operand.

```sh
work=$(mktemp -d)
src=Experiments/SelfHosting
./give package --entry Frontend.Lex --entry Frontend.main \
  examples/collections/Stack.gv Experiments/TypesBcl/ScalarText/Positions.gv \
  "$src/Lexer.gv" "$src/Assemble.gv" "$src/Parser.gv" "$src/Frontend.gv" > "$work/frontend.json"
./give serve "$work/frontend.json" --checked <<'REQUESTS'
{"id":"tokens","entry":"Frontend.Lex","args":["int main(){return 42;}"]}
{"id":"tree","entry":"Frontend.main","args":["int main(){return 42;}"]}
{"id":"error","entry":"Frontend.main","args":["int main(){return 1 + ;}"]}
REQUESTS
```

The host returns each entry's text in `value`. The number token in the first
reply starts at UTF-16 offset 18. The second reply ends with a `Unit` covering
tokens [0, 10), including EOF. Each node gives its kind, first token, exclusive
end and direct child count. The third reply reports `atom` at token 8, the semicolon at UTF-16 offset 22 with width 1. A parse
error is a result from this prototype. A host quota refusal fails the request.
When you're done, remove the temporary package with
`rm "$work/frontend.json" && rmdir "$work"`.

## What changed in the program

* [Lexer.gv](Lexer.gv) uses ordinary returns for keywords. There are no
  one-visit loops to influence compilation. For oversized pure loop steps,
  the [compiler](../../Compiler/DataCompiler.LoopParts.cs) extracts private
  expressions and leaves control flow and loop state in the original step.
  Each plan still has at most 256 activities.
* The scanner, [assembler](Assemble.gv) and [parser](Parser.gv) use
  [Stack<T>](../../examples/collections/Stack.gv) with three distinct frame
  types. [StackChecks.gv](StackChecks.gv) checks pop, reuse of a vacant
  position, old snapshots, empty peek and a six-digit offset.
* [Positions.gv](../TypesBcl/ScalarText/Positions.gv) provides
  `Utf16Width`, `IndexOfCharFrom` and `StartsWithAt`. The lexer uses scalar
  positions for indexing and UTF-16 units for diagnostic spans.

## Pass tokens by value

[Frontend.gv](Frontend.gv) connects two independently packed libraries.

```give
public string main(string source) {
    return Parse(Tokens(source));
}
```

The [scanner](Lexer.gv) returns `Lexeme[]`. Each row carries its kind,
width and diagnostic anchor. A normal row advances by a scalar count. A
diagnostic uses UTF-16 units and consumes no source. A second scan, when
needed for a deferred interpolation error, receives typed `Hint[]` positions.

[Assemble.gv](Assemble.gv) owns `Token` and returns `Token[]`. Each token
has a kind, original text, start and width. The half-open interval from
`leadingStart` to `start` covers its leading trivia. All three offsets
and sizes use UTF-16 units. EOF has zero width and owns any trailing trivia.

[Parser.gv](Parser.gv) takes that array directly. It caches grammar
categories locally for lookahead and reads error spans from the original
tokens. `Frontend.Lex` still offers the JSON inspection report, including
its legacy `syntax` field. The parse entry does not call the report entry.
The final parse result is still text at the host boundary.

[TokenChecks.gv](TokenChecks.gv) replaces one token with a semicolon at
offset 70,003 in a short program. The parser reports that exact offset.
Parsing the original collection still succeeds. The test also checks
supplementary characters, CRLF and trailing whitespace. The [module
rules](../LanguageChecks/Modules.md#record-arrays-between-modules) apply
to any eligible record type.

## Compare with the reference compiler

```sh
python3 -IB Experiments/SelfHosting/check.py
```

The check requires Python 3.10+ and the .NET 10 SDK with F# Interactive.
Use `--no-build` after building `Experiments/Library` in Release. The
[architecture suite](../Architecture/check.sh) runs this check. It packs
five libraries with exact dependency hashes, requires byte-identical
output from the editable and pinned versions, and reopens the saved package.

The original 645 lexer inputs included 197 checkout examples. Read the
current examples from disk and preserve the other 448 as [test data](lexer-inputs.jsonl).
Two of those strings are historical source snapshots. They are inputs to
the scanner and never compiled into the frontend. Newer cases overlap
some of the original inputs, so the total counts comparisons.

The F# files implement the test oracle. They don't participate in the
command above that runs the frontend. The checks distinguish three results.

1. The [lexer comparison](Check.fsx) checks token and trivia text, kinds,
   UTF-16 spans, decoded fragments and diagnostics against the C# lexer.
2. The C# parser receives each token stream separately. Trees, missing
   tokens, diagnostics, imports and source round trips must agree. Some
   files require a [template environment](Context.fsx) to parse in context.
3. The [Give tree comparison](Structure.fsx) checks nesting, child counts,
   full token coverage and the ranges and multiplicity of selected syntax
   kinds. [Malformed examples](ParserCases.fsx) must fail on
   both sides. This doesn't establish full tree or diagnostic equivalence.

The typed sample produced 165 plans with at most 255 activities each.
[LoopPartitionChecks.cs](../ExpressionChecks/LoopPartitionChecks.cs)
checks source origins, competing faults, early exits, host refusal and quotas.
The comparison matched 1,165 inputs including the original 645 and
227 checkout examples in total. It covered 74,566 tokens of 51 kinds
and eight diagnostic codes. The sample parser produced 253 complete
trees with 11,441 matching selected nodes. Both parsers rejected the
15 malformed examples. The [bucket example](../../examples/collections/Buckets.gv)
checks the distinction between `Bucket<T>[]()` and a generic call.
For callers importing Indexes or Give.Buckets, the harness uses actual
imports to supply the generic declarations. The [test harness](Context.fsx)
loads the generic declarations needed by the [parcel desk](../../examples/collections/growth/README.md)
and the [stock counter](../../examples/collections/inventory/movements/README.md).
Both parsers rejected
all 13 deliberately malformed programs. The [loop cases](ParserCases.fsx)
include a runtime start expression, a negative index and a missing start.
The [assembly files](../../examples/collections/assembly/README.md)
exercise closed union declarations and switch expressions. The range
comparison includes every case and switch arm. These counts describe
this fixture.

## Repeat with a managed heap limit

After a Release build of the Library project, run the same comparison
with an explicit limit on the F# comparison process.

```sh
python3 -IB Experiments/SelfHosting/check.py --no-build --heap-mib 768
```

The script sets the limit just for that child process. The harness checks
the runtime's reported limit before running the corpus. The limit covers
the managed heap, including the reference parser and comparison code.
Native allocations, the SDK and the separate compiler processes are
outside this measurement.

A previous run at 1 GiB exhausted memory on `Parser.gv`. The prepared
runner now [allocates cells on demand](../ModelLanguage/Blocks.md#retain-the-fields-of-a-suspended-invocation)
and keeps the cells needed for later field projections. The 1,152-input
comparison completed locally at a verified 805,306,368 bytes. Other inputs and
hosts can need more memory. A general minimum remains unmeasured.

## Remaining work

The fixed sample still passes a flat token array. The
[component boundary](../ArrayChecks/Components.md) now supports nested
token and trivia collections in pure Give functions and typed .NET calls.
The [alternatives example](../ArrayChecks/alternatives/README.md) gives
each token a checked kind and a separate trivia array. Adoption in the
independent frontend remains open. Kinds in this sample are still names,
grammar rules use character codes internally and both output paths still
batch strings by hand.

The long-prefix case crosses 100,000 scalar positions. That says little about
large, token-dense files. Track retained loop state, total allocation and
repeated string construction separately for larger inputs. The parser
also has a 1,024-step
grammar expansion allowance per outer visit and can return a budget error.
See the [language priorities](../../GIVE_ROADMAP.md#self-hosting) for the
remaining compiler and library work.
