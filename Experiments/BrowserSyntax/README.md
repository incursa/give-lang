# Generate Give source for the browser compiler

This isolated consumer of the [syntax pilot](../SyntaxGeneration/README.md)
builds a two-input Give program from editor actions. It doesn't participate
in the production build. The input is a list of construction steps, separate
from Give source. The compiler receives only the printed document.

## Build and generate

Use a .NET SDK with the .NET 10 targeting pack and runtime. Run these
commands from this directory. Restore the project once. With a current
Release compiler, add `--no-dependencies` to the build to reuse it.
Choose a new output directory for each command.

```powershell
dotnet restore --disable-parallel -m:1
dotnet build -c Release --no-restore -m:1 --disable-build-servers
$driver = 'bin/Release/net10.0/BrowserSyntax.dll'
dotnet $driver generate tmp/transform 'x 3 + y *'
dotnet $driver check tmp/check
```

The generated `Sample.gv` declares `main(int x, int y)`, constructs a record
in a local and calls a helper declared later in the document. The helper
returns `(p.x + 3) * p.y`. Inputs 4 and 5 produce 35. `Sample.json` holds
the source and its occurrence table. `Syntax.gv` is the freshly generated
library used for that run.

## Construction and recovery

[BrowserSource.gv](BrowserSource.gv) uses generated factories for every
declaration, statement, expression and delimiter. Supply whitespace-separated
steps in postorder.

| Step | Result |
| --- | --- |
| `x`, `y` | Push a reference to the corresponding input field. |
| Decimal digits | Push one integer literal. The compiler checks its range. |
| `+`, `-`, `*` | Combine the last two values in left-to-right order. |
| `total` | Pop an initial sum and a count. Call a bounded recursive helper that adds the count down to one. |
| `pair` | Construct an `Inputs` record from two values. |
| `wrap` | Construct an `Envelope` containing the top value. |
| `payload`, `unwrap` | Read the inner record directly or through a helper returning `Inputs`. |
| `left`, `right` | Read the `x` or `y` field of the top value. |
| `int`, `inputs` | Push the type `int` or `Inputs`. Type nodes and expressions are distinct. |
| `boxType`, `arrayType` | Wrap the top type in `Box<T>` or `T[]`. |
| `id`, `box` | Pop a type and an expression to build `Id<T>(value)` or `Box<T>(value)`. |
| `copy` | Call `Id` on the top expression and leave inference to the compiler. |
| `value` | Read the value of a box. |
| `duo` | Use two expressions followed by two types to construct `Duo<A, B>`. |
| `first`, `second` | Read a field of a duo. |
| `empty` | Construct an empty array of the top element type. |
| `append`, `at` | Combine an array and a value or index. |
| `count` | Count the elements in an array. |
| `replace` | Build a call to `ReplaceAt` from an array, index and new element. |
| `type?`, `type@` | Insert a missing type or a skipped character before `int`. |
| `group` | Wrap the last value in explicit parentheses. |
| `?`, `@` | Preview a missing operand or a skipped character before zero. |

The stack must finish with one value. `x 4 3 - -` preserves the right-hand
group in `p.x - (4 - 3)`. Full generation rejects recovery tokens, stack
underflow, extra values and attempts to insert arbitrary source. Syntactically
complete output can still fail binding or execution.

The sequence `x y total y pair wrap unwrap left` builds
`Unwrap(Envelope(Inputs(Total(p.x, p.y), p.y))).x`. With inputs 4 and 5
it returns 15. [Declarations.gv](Declarations.gv) adds each required
declaration once. The recursive helper uses a branch with a base case
and a decreasing step. Replacing the step with zero is a valid syntax
edit. Compilation then reports the recursive call. A missing operand
inside a record constructor stays associated with that argument.
In `Inputs(p.x, /* value */)` the Give parser reduces one argument
and a trailing separator. The checks compare that reduction and the
compiler refusal at the closing parenthesis.

The empty group in `Inputs(p.x, (/* value */))` has two recovery sites.
The Give parser expects an operand at the first `)`. The checkout sees
a potential lambda and expects `=>` just after that token. The tests
check each site on its own snapshot. With `(1 + /* value */)`, both
diagnostics point to the missing operand.

[Applications.gv](Applications.gv) builds type arguments and value arguments
in separate lists. For example, `x int box int boxType id value` prints
`Id<Box<int> >(Box<int>(p.x)).value`. A space before the outer closing
bracket keeps both angle tokens distinct from a shift. To construct
`ReplaceAt(Append(int[](), p.x), 0, p.y)[0]`, use
`int empty x append 0 y replace 0 at`. The generator checks slot families.
The compiler checks that the operations accept the supplied types.

The checkout and browser compilers execute array creation, append, count,
replacement and indexing, including a field read from an indexed record.
For `Id<int[]>(Append(int[](), p.x))[0]`, the checkout reports `GV2030`
at the insertion point before the first `]`. The browser reports `GB214`
on that bracket and returns no module. A malformed index has its own
diagnostic and edit location.

Changing `.value` to `.missing` on the result of a generic call must
identify the whole field name. The checkout reports `MS5100` and the
browser reports `GB203`. Restoring `value` must recover the original
document, occurrence map and executable bytes.

[Locations.gv](Locations.gv) resolves a compiler offset against the exact
preview text. Locations use UTF-16 code units and half-open spans. The token
owns its leading, skipped and trailing text. A missing operand owns the
insertion point before the following punctuation. The end of the source
maps to EOF. The success sentinel `-1` has no occurrence.

Edits replace a member name, integer or type name nested in an application
at one occurrence. Declaration names stay fixed. Walking parent
links and child ordinals distinguishes repeated uses of a shared node.
Repair clears only the selected token's diagnostic and skipped text.
An edit can preserve other incomplete tokens in a preview. Complete mode
checks the entire edited document. To edit again, pass the returned snapshot.
Give replays the accepted edits in order and measures locations after each
one. This favors short edits over long sessions. The original snapshot stays
usable, including for a different edit at the same position.

### Editor positions

`syntax.positionAt(doc, offset)` returns a zero-based `{line, column}`.
`syntax.offsetAt(doc, line, column)` reverses it. Both units of CRLF
belong to the preceding line. The empty line after a final line break has
one position at column zero. A supplementary character occupies two columns.
The adapter rejects the compiler's success sentinel, non-integer coordinates
and positions outside the selected line or snapshot.

`syntax.range(doc, index)` returns the half-open `{start, end}` for any
occurrence. Pass `true` as a third argument to include trivia and skipped
text. A missing token's ordinary range is its zero-width insertion point.
Pass the same snapshot to all three methods. Editing produces a fresh line
index and leaves the previous one usable.

## Focused checks

[Checks.cs](Checks.cs) compares exact programs, token spans, edits and
refusals using both checked and prepared execution. The checkout compiler
also runs the printed programs against independent answers, including an
overflowing intermediate result. [MapChecks.cs](MapChecks.cs) checks each
node against its first and last child, walks the checkout token stream and
uses the checkout's source positions as independent expectations for the
browser. The adapter verifies the traversal and token extents before exposing
a snapshot.

To exercise the Give compiler in `Experiments/SelfHosting/WasmCompiler`,
supply a checkout containing its lexer, parser, `Frontend.gv` and Wasm compiler.
The driver compares token and trivia spans from the two lexers, checks the
parser reductions or failure coordinates, and saves the compiler's module
bytes, diagnostic offsets and UTF-8 diagnostic records under the requested
output directory.

```powershell
dotnet $driver check tmp/compiler $compilerRoot
```

For a focused checkout run, append `--filter base`, `--filter records` or
`--filter applications` to the check command. Filtered results have a
separate file name. The Node comparison consumes the full `cases.json`.

## Use the generator in a browser

The Wasm build is opt-in. Point `$backend` at the `Experiments/Library`
directory that contains `BrowserWasm*.cs`, `WasmEncoding.cs` and
`BrowserWasm.mjs`. Reuse a compiler bundle produced with that backend by
the browser compiler's `check.ps1 -Standalone -ArtifactsPath` command. Set
`$compilerArtifacts` to that directory. Its `BrowserWasm.mjs`,
`BrowserWasm.Standalone.mjs`, `compiler.mjs`, `playground.mjs`, `compiler.wasm`,
`offset.wasm` and `give-compiler.wasm` must come from one trusted build
matching `$compilerRoot`. The Node check compares the hosted and standalone
module bytes and refusal offsets on every example. It also compares each
standalone diagnostic with the exact bytes from `Playground.DiagnosticBytes`.

```powershell
dotnet build -c Release --no-restore --no-dependencies -m:1 --disable-build-servers "-p:BrowserBackend=$backend"
dotnet $driver wasm tmp/modules
node check.mjs tmp/modules tmp/compiler $compilerArtifacts
```

Append a Chromium executable path to the Node command to run the
[offline smoke test](smoke.mjs) as well. It writes a self-contained test
page and an isolated browser profile under the system temporary directory.
The browser builds a program, locates and repairs a missing operand
and checks the result with both compilers. It also edits a recursive
call inside a nested record example and runs the corrected program
without a server.

[Modules.cs](Modules.cs) compiles the schema generator and the syntax
consumer as two separate Give applications. [BrowserShapes.gv](BrowserShapes.gv)
adds comparisons, branches, explicit generic calls and empty array construction. The `Generation.BrowserLibrary` and
`Generation.BrowserDiagnostic` images let [the checks](check.mjs) compare the
generated library with the checkout and reject malformed descriptions.
The four `Pilot.Browser*` images implement document construction and edits.
They run with the browser value host. The checkout compiler builds the
consumer modules from the generated library before the browser loads them.

The Wasm command places [syntax.mjs](syntax.mjs) beside the images.
Serve them together. `loadBrowserSyntax` requests the four consumer modules
relative to the adapter URL and checks that the source and preview agree
before returning. A host with the images in memory can instead call
`createBrowserSyntax(instantiateBrowserWasm, images)` with byte arrays
named `source`, `preview`, `occurrence` and `edit`.

This example uses the compiler bundle's `instantiateBrowserWasm`,
`loadProgram` and `compile` from `createWasmCompiler`.

```js
import {loadBrowserSyntax} from "./modules/syntax.mjs";

const syntax = await loadBrowserSyntax(instantiateBrowserWasm);
const steps = "x ? + y *";
const doc = syntax.preview(steps);
const {offset} = compile(doc.text);
const index = syntax.locate(steps, doc, offset);
if (index >= 0 && doc.events[index].token.missing) {
    const fixed = syntax.edit(steps, doc, offset, "3");
    const result = compile(fixed.text);
    if (result.offset === -1) {
        const program = await loadProgram(result.bytes);
        console.log(program.evaluate(4, 5).value); // 35
    }
}
```

For multiple repairs, use `syntax.edit(steps, doc, offset, text, false)`
until the final edit. Compile each new snapshot's `text` to get the next
offset. Passing a plain string to `locate` or `edit` checks it against the
initial unedited document. Passing the snapshot also carries its revision.
Revisions belong to one adapter instance and the original steps.

Use `syntax.source("x 3 + y *")` to generate complete text directly.
A failed Give entry throws an error with its numeric `status`. A compiler
refusal returns an empty module and an offset. Execution has its own result
status. The checks compare all three boundaries separately.
