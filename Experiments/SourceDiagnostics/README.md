# Give source diagnostics

These checks compare source locations across the [reference frontend](../../docs/specs/frontend.md)
and the [Give-written frontend](../SelfHosting/README.md). The same examples
carry independent expectations for acceptance, diagnostic code and UTF-16 span.
These checks exercise the offset and byte entries. The standalone compiler
also provides a [diagnostic entry](../BrowserWasm/README.md#standalone-diagnostic-abi)
with browser-specific codes, messages and UTF-16 spans.

## Reserved names

```give
namespace Sample;
int Sum(int a,int b){return a+b;} public int main(){return Sum(7,3);}
```

`Sum` is an identifier in the syntax tree. It names a built-in operation, so
the binder rejects the function declaration with `MS5103` even if nobody calls
it. In the example with CRLF, the diagnostic covers `[23,26)` in the original
file, starting at line 2, column 5 for display. With the shorter
`namespace Trial;` and CRLF the same name starts at offset 22.
With `namespace Sample;` and a space, offset 22 means line 1, column 23.

A standalone editor analysis also reports `MS5107` on the two-argument call.
Package construction stops at the declaration. A field named `Sum` and a
helper named `sum` are valid. Turning `Sum` into a keyword would reject
valid syntax.

## Run the checks

From the repository root with the .NET 10 SDK, restore once and build the
focused project.

```sh
dotnet restore Experiments/SourceDiagnostics
dotnet build Experiments/SourceDiagnostics -c Release --no-restore -m:1
dotnet Experiments/SourceDiagnostics/bin/Release/net10.0/SourceDiagnostics.dll --filter reference
```

The reference check also constructs and reparses a declaration, repairs and
reintroduces it through edits, and checks two files with equal token spans in
both document orders. A diagnostic must retain the actual source snapshot.

To check the Give compiler, supply a repository root containing
`Experiments/SelfHosting/WasmCompiler` and its source dependencies. Use `.` for
a checkout containing both frontends. The diagnostic query expects the compiler's
`Build` to return UTF-16 source offsets and `ReadDeclarations` to return token
indices. Build the query and compiler together when updating the frontend.

```sh
dotnet Experiments/SourceDiagnostics/bin/Release/net10.0/SourceDiagnostics.dll --filter browser .
```

This reads Give sources without modifying them. It reopens the compiled package
and exercises `Browser.main`, `Playground.ErrorOffset` and
`Playground.SourceErrorOffset` in the checked and prepared runners.
Rejection requires empty bytes and the exact source offset. Success requires
a Wasm header and offset `-1` from both queries. The default browser checks
include the ordering cases. Outside that subset, both queries must agree
on the exact offset. In the ordering cases a changed offset must select the
first reference diagnostic, and the original offset must also identify a
reference diagnostic.

The expression checks distinguish a call with the wrong number of arguments
from a call with an invalid argument. The former points at the name. The
latter points at the expression passed in that position. Other checks cover
grouped expressions, initializers, operand types, record fields, return values
and integer limits. Running emitted modules in a browser is a separate check.

## Locate a diagnostic in Give

[Locations.gv](Locations.gv) imports [Give.Text](../TypesBcl/ScalarText/Positions.gv).
Pass the exact source string used for compilation and a zero-based UTF-16
offset to `Frontend.Diagnostics.Locate`. The returned `LinePosition` has
zero-based `line` and `column` fields. Add one to each for display. A tab
counts as one UTF-16 unit. Both units in CRLF belong to the preceding line.
A lone CR or LF starts a new line immediately after the break.

- Skip lookup on success (`-1`). Offsets outside the snapshot fail the
  requirement, including negative values.
- End of file is valid, including an empty line after a final line break.
- A point between surrogate halves retains its UTF-16 column. Give text
  indexing counts scalars, so don't use the offset as a string subscript.
- For a reference diagnostic, locate both ends of its half-open span in
  its original document. The browser compiler supplies only the start.
  Recompile after an edit before placing a new marker.

`DiagnosticLineText` returns the original line without its terminating CR,
LF or CRLF. It preserves whitespace, combining marks and supplementary
characters. Render the result as text, for example with `textContent`. This
is a source slice, so the UTF-16 column can exceed the slice length at the
second unit of CRLF.

The checked and prepared runners compare both scalar projections with
`SourceText.GetLinePosition`, compare line text with the original source
and exercise failed requirements.

```sh
dotnet Experiments/SourceDiagnostics/bin/Release/net10.0/SourceDiagnostics.dll --filter positions
```

## Exercise browser WebAssembly

`DiagnosticLine` and `DiagnosticColumn` each take `(text, int)` and return
an `int`. `DiagnosticLineText` takes the same inputs and returns `text`.
The browser check loads the entries with the browser value host in Node,
calls the compiler adapter, verifies error positions and executes the
accepted programs.

When the backend supplies `BrowserWasm.Standalone.cs` and its matching
`BrowserWasm.Standalone.mjs`, the check also emits the import-free compiler
and compares its offsets and bytes with the hosted compiler. Use a Node
runtime supporting WebAssembly GC and exception handling for this path.
The location entries still use the browser value host.

Select a trusted browser backend directory containing `BrowserWasm*.cs`,
`WasmEncoding.cs` and `BrowserWasm.mjs`. The compiler root also needs the
`compiler.mjs` adapter. For a checkout containing both, run the following
from the repository root in PowerShell.

```powershell
$backend = (Resolve-Path Experiments/Library).Path
$out = "Experiments/SourceDiagnostics/bin/Release/net10.0"
dotnet build Experiments/SourceDiagnostics -c Release --no-restore -m:1 "-p:BrowserBackend=$backend"
dotnet "$out/SourceDiagnostics.dll" --emit-wasm .
node "$out/check.mjs" .
```

Only the optional build includes the backend sources. Use the same compiler
root for emission and the Node check. Generated modules and fixtures stay
in the build output directory.

To run the same checks offline in a browser, generate the test page after
emission and open the printed file URL.

```powershell
node "$out/check.mjs" . --html
```

The page embeds the trusted adapters, compiler modules and source fixtures.
It needs no server. Generating the page doesn't run the checks. A passing
page displays the position and source case counts and names the paths it ran.
The shared [test runner](verify.mjs) checks the accepted programs, compares
the bytes and offsets on both paths when available, and verifies that
subsequent requests leave earlier programs intact.

For a browser client, build [SourceOrder.gv](SourceOrder.gv) with the
compiler sources in the same package. Pair `Browser.main` with
`Playground.SourceErrorOffset` when emitting both the hosted diagnostic
module and the standalone compiler. The latter exports `errorOffset`.
An existing build paired with `Playground.ErrorOffset` continues to report
the token where compilation stopped until it is rebuilt with the source query.

Instantiate the trusted `line.wasm`, `column.wasm`
and optionally `line-text.wasm` modules with `instantiateBrowserWasm`. Pass
the source and the compiler's offset to each entry. Read `value` only when
`status` is zero. A failed offset requirement returns status 4. Skip all
three calls on a successful compilation.

An invalid browser value, such as a non-integer offset or a string with an
unpaired surrogate, fails with host status 5. The standalone compiler
adapter rejects malformed source text with `TypeError`. These failures
have no source location. Don't replace invalid text before compilation
or reinterpret a host failure as a diagnostic at offset zero.

## First diagnostic when the helper follows the call

Reversing the declarations changes which error appears first. This example
has CRLF after the namespace and LF after `main`.

```give
namespace Sample;
public int main(){return Sum(7,3);}
int Sum(int a,int b){return a+b;}
```

The reference editor reports `MS5107` on the call at `[44,47)` followed by
`MS5103` at `[59,62)`. The package reports the first of these. Use the
ordering checks to compare that first offset with the Give compiler. They
also cover unbound references before reserved functions and parameters, a
valid earlier body, and a valid forward call.

```powershell
$out = "Experiments/SourceDiagnostics/bin/Release/net10.0"
dotnet "$out/SourceDiagnostics.dll" --filter ordering .
node "$out/check.mjs" . --ordering
```

These filters run just the ordering subset. The first command needs only
the ordinary build and the Give compiler source root. The second uses the emitted browser modules described above. Both
commands require the same offset.

The compiler reads declarations before checking bodies. A bad declaration
can therefore stop compilation before an earlier body is visited.
`SourceErrorOffset` uses the compiler's typed tokens, parsed nodes and
declaration checks. On a declaration failure it can query the surviving
siblings, including usable declarations that follow the failure. Token
indices still address the original source. Only an earlier error can
replace the original one. A call to a helper with a rejected parameter
must not become an unknown call just because the declaration was omitted.
The query cannot publish code from a recovery tree or turn rejection
into success.
