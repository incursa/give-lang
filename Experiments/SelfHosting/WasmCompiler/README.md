# Give browser compiler experiment

Build one offline HTML file, open it in a browser and edit Give source.
Compilation and execution happen in the tab. Download the generated program
as a standalone WebAssembly module. The offline page runs import-free programs.
For stream I/O use the [Console host](#console-programs).

## Run from the checkout

Use PowerShell, a .NET SDK with the .NET 10 targeting pack and runtime,
and a current Node release. The Library project must already be restored.
The default build uses one worker and `--no-restore`. Add `-NoBuild` to
reuse a current Release Library.

```powershell
$dir = 'Experiments/SelfHosting/WasmCompiler'
& "$dir/check.ps1" -Page ./give-playground.html
```

### Verify one compiler across all suites

Each selection uses [Compiler.gv](Compiler.gv) and [Wasm.gv](Wasm.gv).
The default suite includes generic calls that pass computed text through
records, unions and arrays. Use fresh output directories for both builds.

```powershell
& "$dir/check.ps1" -Standalone -ArtifactsPath ./shared -Page ./playground.html
& "$dir/check.ps1" -NoBuild -Standalone -Comparison StandardLibrary -ArtifactsPath ./stdlib
& "$dir/check-unified.ps1" -Shared ./shared -StandardLibrary ./stdlib -NodeOnly
```

The last step checks the compiler and adapter hashes, replays both builds
and runs [Records](../../BrowserCompilerVerification/RecordsOptionals/README.md)
and [Generics](../../BrowserCompilerVerification/RecursionGenerics/README.md)
against the same packaged image. Omit `-NodeOnly` with the browser prerequisites
from both guides installed. The older `-Comparison Records` and
`-Comparison Generics` switches select small smoke tests only.

### Compile the compiler to WebAssembly

For an import-free compiler, use a Library source directory that contains
`BrowserWasm.Standalone.cs` and the matching `BrowserWasm.Standalone.mjs`.
Omit `-BrowserBackend` when those sources are already in this checkout.
Use new output paths. With an independent target checkout the command is

```powershell
& "$dir/check.ps1" -NoBuild -Standalone -BrowserBackend ../target/Experiments/Library `
    -ArtifactsPath ./compiler-output -Page ./give-wasm.html
```

Open the generated HTML file in a browser with WebAssembly GC, exception
handling, multi-value results and bulk memory. The page bundles the
standalone compiler, the byte transfer adapter and the program runner.
The compiler has **zero imports**. Programs without `Give.Console` also have zero imports.
The worker can terminate a long compilation. The standalone compiler lets
the host reclaim old frames without imposing a cumulative allocation count.
It retains the evaluator's stack resumption checks. The adapter grows the
private source window to fit the UTF-8 edit. The compiler validates the byte
length, decodes Unicode scalars and reports diagnostics in UTF-16 units.
Ordinary Give values and the emitted program keep their own size limits.
There is no model interpreter or service in this page.

To integrate the compiler in a worker, use these files from the same build.
When distributing the compiler, include [LICENSE](../../../LICENSE),
[NOTICE](../../../NOTICE) and the [Unicode notice](../../ConsolePortable/Unicode-LICENSE.txt).
The [static packer](../../BrowserWasm/README.md) includes them in either profile.

| File | Purpose |
| --- | --- |
| `give-compiler.wasm` | The Give pipeline compiled to one module with `memory`, `run`, `errorOffset` and the optional [`diagnostic` export](../../BrowserWasm/README.md#standalone-diagnostic-abi) |
| `BrowserWasm.Standalone.mjs` | Validate the compiler ABI, encode source as strict UTF-8, copy the result or read the first diagnostic and UTF-16 span |
| `playground.mjs` | Validate and run a generated program with integer inputs |

For example, run the following Node module in the output directory.

```js
import {readFileSync} from "node:fs";
import {createStandaloneCompiler} from "./BrowserWasm.Standalone.mjs";
import {loadProgram} from "./playground.mjs";

const module = await WebAssembly.compile(readFileSync("give-compiler.wasm"));
const compile = createStandaloneCompiler(module);
const {bytes, offset, diagnostic} = compile("int main(int x){return x+2;}");
if (offset !== -1) throw new Error(diagnostic?.message ?? "Give refused the source at " + offset);
const program = await loadProgram(bytes);
console.log(program.evaluate(40));
```

`-ArtifactsPath` preserves evidence including the checked compiler model,
source cases, program images, calls and refusal offsets. Executable driver
assemblies build in this experiment's ignored `bin` directory when evidence
is retained. Use only a trusted compiler build. A requested target failure
stops publication of the page.

### Other verified paths

With `-BrowserBackend` alone, the page uses `compiler.wasm` and `offset.wasm`
with the JavaScript value host `BrowserWasm.mjs` and [compiler.mjs](compiler.mjs).
This also runs when the browser backend is present in the current checkout
and no standalone build was requested. Without those sources the script
identifies the package adapter path. The standalone check runs all three
paths against the same examples.

### Run the page or a single file

The page starts with a squared distance example. Inputs `3, 4` return 25.
Try a missing operand or a checked overflow. An edit clears the old download.
A dedicated worker handles the editor's source, with a 20 second preview
budget. Use a browser with WebAssembly, Blob workers and gzip DecompressionStream.
Open the generated page. [page.html](page.html) is its build template.
Expand **Licenses and notices** to read the embedded texts without a network connection.

To compile just one file, use a new destination. Node validates the module
before publication. A refusal leaves the destination untouched.

```powershell
& "$dir/check.ps1" -NoBuild -Source "$dir/Example.gv" -OutFile ./example.wasm
node -e "const b=require('node:fs').readFileSync('example.wasm'); console.log(new WebAssembly.Instance(new WebAssembly.Module(b)).exports.run(3,4))"
```

## Who compiles what

- The reference compiler builds the Give compiler application into an
  entry package. The editor has no C# dependency. In the package-only
  comparison [host.mjs](host.mjs)
  evaluates the trusted package in JavaScript with five integer kernels
  from PlanWasm and the [signed LEB128 step](Digit.gv) from ConsoleWasm.
  JavaScript manages calls, selections, loops, records, immutable columns,
  text and byte operations. This adapter is specific to this pure package.
  Never pass it arbitrary models or use it as a general model verifier.
- [Browser.gv](Browser.gv) receives only source. The existing Give
  [lexer](../Lexer.gv), [assembler](../Assemble.gv) and [parser](../Parser.gv)
  hand typed tokens and postorder nodes to [Compiler.gv](Compiler.gv).
  Give checks the subset's declarations, resolves references, orders
  functions by dependency, checks operand types and assigns local slots.
  [Wasm.gv](Wasm.gv) writes signatures, instructions, section lengths and
  the entire binary. The host neither parses the input nor patches its bytes.
- The browser backend compiles the entire Give pipeline to Wasm functions.
  The standalone version includes storage, text, bytes and typed columns
  in the module. The two-entry comparison imports these operations.
  ConsoleWasm, PlanWasm and Flow have different input or host contracts.
  [GAPS.md](GAPS.md) gives the target probes and reproducers.

## Supported programs

Use one file with a single int-returning `main` and zero or more int
parameters. A simple namespace is optional. A namespaced main must be public.
Helpers can take and return int, bool, char, text, arrays and finite records,
including nested records. Calls and record fields can refer to later
declarations. Each scalar leaf uses one private Wasm result. Selecting a
subrecord keeps its declared type and leaves sibling faults dormant. The
layout allows 32 levels and checks that offsets fit an int. Built-in
operation names such as `Sum` cannot declare helpers or variables. Lowercase
`sum` and a field named `Sum` are distinct.

- Concrete records can declare read-only operations alongside fields.
  For example, `record Span{int start;operation int Width(){return self.end-self.start;}int end;}`
  takes two constructor arguments. Both `Span(2,n).Width()` and a call on
  a local of type `Span` resolve against the same declaration.
- Bind an expression-bodied function with `var read=()=>o.value;` or
  `var read=(int x)=>Optional(x!=0,36/x).value;` and call it in that
  scope. Captures retain their values at declaration, including dormant
  faults. A later assignment to the original local leaves the capture intact.
- A private generic helper can pass through, rebind or choose between
  values of one or two type parameters. Use `T Pick<T>(bool ok,T a,T b){return
  if(ok){a}else{b};}` with either `Pick(true,n,0)` or `Pick<int>(true,n,0)`.
  The compiler checks the open body even if no caller uses it.
- Match a closed union with an exhaustive switch. Each arm binds only
  its own payload. View projections use declared fields and validators.
  Generic equality and casts use the declared equality and ordinal keys.
- Construct private data records with explicit type arguments, including
  `Box<Box<int>>(Box<int>(n))` for `record Box<T>{T item;}`. Records can
  have two type parameters. Closed records can be passed through helpers
  and nested in other products. Their type arguments are part of their
  identity. Generic fields can contain arrays of the type parameter,
  another record with the same parameters in order, or an array of those
  records. For example, `record Shelf<T>{Box<T>[] boxes;}` preserves
  the type of `boxes[i].item`. A unary record can forward its type with
  a fixed scalar in a pair such as `Pair<T,int>`.
- Declare a typed or inferred local and rebind it with `=`. Integer locals
  also support compound arithmetic and increment or decrement. Record
  replacement reads all input fields before updating any destination.
  Parameters and loop indices are read-only.
- Use checked decimal, hexadecimal and binary integers. A literal outside
  the signed 32-bit range can participate in signed 64-bit sums, differences
  and choices before a checked `int` cast. This also works in initializers
  such as `const int Limit = (int)(0x8000_0000 - 1);`. Either arm of an
  `if` expression can widen its result. Only the selected arm supplies the
  value. Each operation checks its own width, so a later widening cannot
  repair an earlier overflow. The compiler rejects `(int)2147483648` even
  in a skipped branch. It checks a computed value when demanded, so
  `(int)(n+2147483648)` returns zero at the minimum int and overflows at zero.
  The exported arguments and result still use signed 32-bit integers.
- Use unary operators, comparisons, bitwise
  operators, shifts, short-circuit Boolean operators, calls, projections
  and `if (test) { yes } else { no }` expressions. A test can be bool or int.
- A scalar helper can return a direct call to itself. Start the guard with
  an integer parameter compared with a literal or an unchanged parameter.
  Each transfer must move that counter toward the bound by a positive
  literal step. Both `if` statements and conditional return expressions
  work. The emitted loop evaluates all next arguments before replacing
  any parameters. See the [source rules](../../DeveloperPreview/Language.md).
- Use scoped blocks, statement branches and early returns. Every function
  path must return a value. Counted loops evaluate their start and exclusive
  bound once. Nested loops can carry several local values. `break` and
  `continue` target the innermost loop.
- Start an owned array with `int[]()`, `bool[]()`, `char[]()`, `string[]()`
  or an empty array of a concrete record type. `Append(a,x)` and
  `ReplaceAt(a,i,x)` return new values. `Count(a)` reads the length.
  Use a zero-based index or a distance from the end such as `a[^1]`.
  Out-of-range reads and replacements signal `Bounds`. A `foreach` loop
  iterates over the value at loop entry, even if its source is rebound.
  Arrays can travel through private helpers and record fields.
- Typed locals include constructed types such as `Box<int>[] rows=Box<int>[]();`.
  For example, this program returns 47 for an input of 5. The replacement
  preserves the first version.

  ```give
  int main(int n) {
      int[] a = Append(int[](),n);
      var b = ReplaceAt(a,0,42);
      return a[^1] + b[0];
  }
  ```
- Use `Optional(test,value)` for owned int, bool, char or text. Its
  integer `.hasValue` demands only the test. The absent `.value` is zero,
  false, the null character or empty text. `Require(test,value)` fails
  with `Contract` on a false test. `Recover(value,fallback)` selects the
  fallback only on failure. `Attempt(value)` exposes integer `.ok`,
  integer `.error` and a typed `.value`.
- `Require`, `Attempt` and `Recover` also accept concrete records.
  Recovery checks every field of the selected record in declaration order.
  On a failed attempt a scalar yields its default. Reading the masked
  record value fails with `Contract`. A named record `R` has an implicit
  `RResult` unless a source declaration already uses that name.
- String literals accept JSON escapes, including paired surrogates.
  `Length` counts UTF-16 code units. `CodePointCount`, `CodePointAt`,
  indexing and `foreach` use Unicode scalars. Text and character values
  can travel through records, helper calls, choices and assignments.
  The generated program interns decoded literals in private Wasm memory.
  `FormatInt(x)` produces signed decimal text, including the minus sign for
  negative values. For example, `Length(FormatInt(-42))` returns 3. Formatted
  strings use the same scalar layout as literals. Equality compares their
  contents without Unicode normalization. Use `CodePoint`, `Concat`, text
  addition and ranges such as `name[1..^1]` to produce new strings.
- Construct bytes with `Byte`, `Utf8` or `Unhex`. Use `Slice` or a range for a
  local window and `Retain` to give it an owned result. `ReplaceByte` and
  `ConcatBytes` preserve the original buffer.
- Declare module constants and procedure preconditions with `requires`.
  Initializers are checked even when unused. An unselected branch or
  field can contain a dormant fault.

The program stores array edits in private Wasm memory after its text literals.
Each column has a chain of 16-byte nodes with the length, previous version,
index and value. A read visits edits back to the most recent write to
that index. A record array also tracks row presence independently so
reading one field needn't evaluate a sibling failure. The allocator grows
memory by pages and reuses it from the start on each exported call.
Exhausting host memory can trap. This experiment doesn't model the
reference runner's storage quotas.

Other call cycles, general imports, block-bodied or escaping lambdas, other host effects and the full standard library are outside this
slice. This independent subset checker does not reproduce every reserved
name rule, resource limit, diagnostic or recovery choice of the full binder.

The Give entry returns empty bytes on refusal. `Playground.ErrorOffset`
returns a UTF-16 offset on failure and −1 on success. Generated programs
export `run(...i32)` returning `[status, value]` and `main(...i32)` returning
the value or trapping. Status 0 means success, 1 overflow, 2 division by
zero, 3 bounds, 4 contract failure and 5 invalid value. An internal i64 carries status
alongside the original 32 bits.
A caller can ignore a fault in an undemanded argument or field. Private
producer evaluation can be eager. The subset accepts pure inputs.

## Console programs

Compile a namespace with `import Give.Console;` and one public `int main()`
or `int main(int n)`. The optional `serial` modifier is accepted. Use
[Welcome.gv](../../ConsoleChecks/Welcome.gv) for a prompt with a guarded
read and [Details.gv](../../ConsoleChecks/Details.gv) for capability
queries, numeric formatting, styled text and grapheme selection.

Use the standalone compiler adapter above. Pass the returned bytes to
[GiveConsole.mjs](../../ConsolePortable/GiveConsole.mjs) in Node. For example,
from the checkout root with artifacts in `shared` run this as an ES module.

```js
import {readFileSync} from "node:fs";
import {createStandaloneCompiler} from "./shared/BrowserWasm.Standalone.mjs";
import {bind} from "./Experiments/ConsolePortable/GiveConsole.mjs";

const compile = createStandaloneCompiler(new WebAssembly.Module(readFileSync("shared/give-compiler.wasm")));
const {bytes, offset} = compile(readFileSync("Experiments/ConsoleChecks/Welcome.gv", "utf8"));
if (offset !== -1) throw Error("Refused at UTF-16 offset " + offset);
const input = Buffer.from("Sam\n").values();
const run = bind(bytes, () => input.next().value ?? -1, text => process.stdout.write(text));
const [status, exitValue] = run();
```

- The case-sensitive `give` imports return a status and an i32 or externref.
  The exported `run` returns two i32 values. A fault returns a nonzero status
  and zero exit value. Fixed memory holds literal bytes when required.
- Use `Write`, `WriteLine`, `WriteStyled` and `WriteLineStyled` as statements.
  Messages accept text, int, bool and char. Styles require text. Only
  `WriteLine` accepts an empty argument list. `Read`, `ReadLine` and
  `HasLine` require a parameterless main. `SupportsStyle`, `SupportsColor`
  and `IsInteractive` return bool.
- `GraphemeCount`, `GraphemeAt` and `DisplayWidth` use the Unicode 17
  [scanner](ConsoleText.wat) in the emitted module. The compiled host
  exposes code-point operations only. Its indexed access scans from the
  start of the text, so measuring long inputs can take quadratic time.
  To refresh the scanner, run `wat2wasm ConsoleText.wat -o bin/text.wasm`
  with WABT 1.0.39 and `./UpdateConsoleText.ps1 bin/text.wasm` in this
  directory. The script embeds the function and the
  [property table](../../ConsolePortable/unicode17.json) in Wasm.gv.
  See the [Unicode license](../../ConsolePortable/Unicode-LICENSE.txt).
- The Console subset supports local bindings, branches, scalar expressions
  and returns. It evaluates local initializers in order and stops at the
  first fault. It does not implement lazy recovery, loops or helper
  declarations. The existing integer playground runner cannot bind streams.

Run `node Experiments/SelfHosting/WasmCompiler/console-check.mjs shared`
after a standalone build. Add `--browser` with the Records browser
prerequisites to compile in Chromium and WebKit workers. The workers
execute a read with a test host and send emitted bytes to Node for binding
with the synchronous stream host.

## Maintaining the sequence runtime

[Sequence.wat](Sequence.wat) defines the private leaf function for allocation,
copying and encoding. It uses the same two-word header as literal text.
After changing it, use WABT 1.0.39 to run
`wat2wasm Sequence.wat -o bin/sequence.wasm` in this directory, then run
`./UpdateSequence.ps1 bin/sequence.wasm` to refresh the body embedded in
[Wasm.gv](Wasm.gv). Ordinary compiler builds use the embedded body.

## Checks

`check.ps1 -NoBuild` runs the differential cases and backend probes.
[Check.cs](Check.cs) compares checked and prepared Give emission and
independently compiles the same examples with the C# reference compiler.
When a managed link exceeds 1,023 dependencies, the driver inlines
single-use pure calls and revalidates that closure for the two managed
runs. The browser backends consume the original serialized Give package.
[check.mjs](check.mjs) validates both exports in Node, compares values
and fault categories against the reference and recompiles the inputs with
the browser adapter. Successful bytes and refusal offsets must match.
The standalone check also rejects malformed UTF-8, unpaired UTF-16,
out-of-range byte windows and an incorrect compiler ABI. It recompiles
every edit and executes the programs from the returned bytes. The page
check runs the actual worker payload, including edits and download bytes.
Each shared rejection must agree with the reference diagnostic code and
its exact UTF-16 position, including on later lines. The Give entry returns
the offset. The reference compiler supplies the expected code. Tests keep
valid Give outside this subset separate from shared rejections.
[playground.mjs](playground.mjs) is the shared client for emitted programs.
