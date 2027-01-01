# Give.Console across hosts

[Welcome.gv](../ConsoleChecks/Welcome.gv) is the complete interactive program.
[Details.gv](../ConsoleChecks/Details.gv) exercises the host profile, style,
scalar input and grapheme indexing. [Measure.gv](../ConsoleChecks/Measure.gv)
uses only a pure operation. The existing [core contract](../ConsoleChecks/README.md)
covers line framing, ownership and previous artifacts.

## Run and verify

From the checkout root with .NET 10, Python 3 and Node 25 on a POSIX host, run

```sh
for project in Library RecordRunner ConsoleChecks PlanWasm; do
  dotnet build Experiments/$project -c Release -m:2 -nr:false || exit 1
done
dotnet Experiments/ConsoleChecks/bin/Release/net10.0/ConsoleChecks.dll
./give test Experiments/ConsoleChecks/Welcome.gv
./give run Experiments/ConsoleChecks/Welcome.gv -
```

Generate the offline browser page and run the same compiled program with WASI.

```sh
out=tmp/console-demo
node Experiments/ConsolePortable/build.cjs "$out"
node Experiments/ConsolePortable/check.cjs "$out"
python3 -B Experiments/ConsolePortable/terminal.py "$out"
printf 'A界\n' | node Experiments/ConsolePortable/wasi.cjs "$out/Welcome.json" "$out/Welcome.wasm"
```

Open `tmp/console-demo/Welcome.html` directly. The page embeds the source,
compiled plan, matching Wasm, Unicode table and adapters. It makes no network
requests. Node can issue an experimental WASI warning on stderr.

On macOS, check the generated page in an ephemeral WebKit view. The test submits a name containing a joined emoji and a decomposed accent. It checks the two graphemes and three display cells at a width of 320 pixels. Three more runs exercise an empty line, literal markup and **End input**. Submitting an empty line reports zero characters. Ending the input without a line reports `No input`.

```sh
swiftc Experiments/ConsolePortable/WebKitCheck.swift -o "$out/webkit-check"
"$out/webkit-check" "$out/Welcome.html"
```

VS Code's Run command uses redirected streams. Styled writes are plain and capability queries return false. To try terminal styling, run the program directly with a supported terminal and explicit stdin.

## Styles and capabilities

Use `Console.WriteStyled(value, style)` or `Console.WriteLineStyled(value, style)`.
The first argument follows ordinary output formatting. The second is text.
Use `plain` alone or separate tokens with one ASCII space. Tokens are lowercase.

* Choose one foreground from black, red, green, yellow, blue, magenta, cyan and white.
* Prefix a color with `on-` for one background.
* Add `bold` and `underline` at most once each.

For example, `"bold white on-blue"` selects three attributes for just that write.
Unknown or repeated attributes, styles outside 1..64 UTF-16 units, and C0/C1
controls in styled messages fail with InvalidValue on .NET. Validation applies
even on a plain stream. Only WriteLineStyled supplies its final LF. Existing
Write and WriteLine still pass text through literally, including controls.
Use trusted input for raw terminal output.

`Console.SupportsStyle()`, `Console.SupportsColor()` and `Console.IsInteractive()`
return bool snapshots. These and styled output share the existing ordered
stdout resource. The host binds exact ungrouped names, signatures and effects.
A WriteLine-only host cannot accept a program asking for the new operations.

| Host | Behavior |
| --- | --- |
| .NET CLI | Output terminal and nonempty TERM other than dumb enable ANSI. Nonempty NO_COLOR disables color while retaining emphasis. Interactivity requires both terminal streams and explicit stdin. Each styled run restores default attributes. |
| Embedded .NET | Pass ConsoleCapabilities to ConsoleHost.CreateRunner. Defaults are plain and noninteractive. |
| Browser | GiveConsole.browser creates isolated spans using textContent and an eight-color palette. Its caller supplies input and chooses interactivity and color. |
| WASI Preview 1 | The Node adapter uses fd_read and fd_write, a private scratch page and explicitly supplied descriptors. Output is plain UTF-8. |
| No I/O | Pass an empty host to GiveConsole.run for Measure. A missing required callback fails before execution, even in a guarded branch. |

## Unicode 17

The three pure hooks have no resource. They are available to value helpers.
They currently require the Give.Console import and a provider with the same
Unicode table. A future Give implementation could consume that table directly.

| Expression | Result |
| --- | --- |
| `Console.GraphemeCount(text)` | Number of extended grapheme clusters |
| `Console.GraphemeAt(text, index)` | Zero-based cluster as original text. Invalid indices fail with Bounds on .NET. |
| `Console.DisplayWidth(text)` | Single-line cell estimate. Rejects C0/C1 controls including tabs and line breaks. |

The deterministic estimate charges zero for clusters consisting only of
marks, format characters, extend characters or default ignorables. Other
clusters cost two if they contain a visible wide or fullwidth scalar or
use emoji presentation, including emoji variation and keycap forms.
Ambiguous width defaults to one. Font rendering and cursor locations can
differ. No normalization is performed. Indexing scans from the start.

Both hosts consume the same checked-in Unicode 17.0 property ranges from
ICU 78. The generator is only required to reproduce the data. See the
[Unicode license](Unicode-LICENSE.txt). With ICU 78 installed at ICU, run

```sh
cc -I"$ICU/include" -L"$ICU/lib" Experiments/ConsolePortable/generate.c -licuuc -o tmp/generate-console
tmp/generate-console > tmp/unicode17.json
cmp tmp/unicode17.json Experiments/ConsolePortable/unicode17.json
```

## Standalone Console commands

Use the checkout launcher with a .NET SDK that can target .NET 10, the
Native AOT packs and platform linker, Python 3, and Node 26 with npm.
The WASI build uses AssemblyScript to compile the generated functions and
[stream and text helpers](wasi.ts) into one module. Set `GIVE_ASC` to the
absolute path of a trusted compiler. The build does not download it.

From the repository root in a POSIX shell, choose fresh output directories.

```sh
mkdir -p tmp/native tmp/modules
npm install --prefix tmp/wasi --ignore-scripts --no-audit --no-fund assemblyscript@0.28.21
export GIVE_ASC="$PWD/tmp/wasi/node_modules/assemblyscript/bin/asc.js"
for app in Measure Welcome Details; do
  src="Experiments/ConsoleChecks/$app.gv"
  ./give compile --target aot "$src" "tmp/native/$app" || exit 1
  ./give compile --target wasm --wasi "$src" "tmp/modules/$app" || exit 1
done
printf 'Ada\n' | tmp/native/Welcome/GiveApp
printf 'Ada\n' | node --no-warnings Experiments/ConsolePortable/run-wasi.mjs tmp/modules/Welcome/GiveConsole.wasm
```

The native deployment is just `GiveApp` (`GiveApp.exe` on Windows).
The publisher leaves the CIL and executable digests in `api.json` for
inspection. The executable uses the terminal profile above. No Give or
.NET installation is required on a compatible destination machine.

The WASI directory contains only `GiveConsole.wasm`. A Preview 1 runtime
can run it directly, for example with
`wasmtime tmp/modules/Welcome/GiveConsole.wasm`. The Node example is a
generic WASI launcher. It provides no Give callbacks. The module exports
`memory` and `_start`. It uses `fd_write`, `proc_exit`, and, as needed,
`fd_read`, `args_sizes_get` and `args_get`. Text lives in linear memory.
Streams use UTF-8. Capabilities are false and styled writes validate their
arguments before emitting plain text. Neither compilation grants filesystem,
clock, environment or network access to the Give program.

Use `int main()` for stream reads. Pass one argument for `int main(text)`
or `int main(int)`. Only the integer form treats `-` as a request to read
the decimal value from stdin. Measure returns the display width as the
process exit code. Exit values must be in 0 through 125. A failed operation
writes a diagnostic to stderr and exits with 1. An empty input stream makes
Welcome print `Name? No input` and exit with 1 without a diagnostic.

To start from an existing verified package, use the same options after
`compile-plan`. After running the browser demo build above, for example,

```sh
./give compile-plan --target wasm --wasi tmp/console-demo/Welcome.json tmp/reopened
./give compile-plan --target aot tmp/console-demo/Welcome.json tmp/reopened-native
```

Run the following after building the fixtures and the Release projects
listed above. Each isolated test copies only the executable or Wasm module.
The live prompt check keeps stdin open after a bare CR.

```sh
python3 -IB Experiments/ConsolePortable/standalone.py tmp/native
python3 -IB Experiments/ConsolePortable/standalone.py tmp/modules --wasi
node Experiments/ConsolePortable/compiled.mjs --wasi
```

### Where to bind a system resource

[ConsoleHost](../MapExecution/ConsoleHost.cs) checks the closed entry
against exact signatures, effects and resource identities.
[ConsoleTarget](../Library/ConsoleTarget.cs) shares the order of demands,
guards, recovery and loop visits across emitters. Keep each resource's
permission checks at the model boundary. Bind only supported operations
to the selected deployment. The [CIL emitter](../Library/Cil.Console.cs)
calls [ConsoleProgram](../Runtime/ConsoleProgram.cs) directly. Native AOT
links that CIL. The [WASI emitter](../Library/ConsoleWasi.cs) compiles
operations into the module and uses Preview 1 for process and stream access.
Both use the Unicode 17 ranges above. Include the [Unicode license](Unicode-LICENSE.txt)
in distribution notices. Each new resource needs its own explicit host
contract and refusal tests before an emitter can use it.

## Compiled Console applications

`give compile --target wasm` and `give compile-plan --target wasm` produce
`GiveConsole.wasm`, the [synchronous Node host](GiveConsole.mjs) and
`api.json` for a supported Console entry. Run `node GiveConsole.mjs` in
that directory. An `int main(int)` entry takes a decimal argument or
`-` for an integer from stdin. Stream reads require `int main()`.

The module exports `run`, returning an integer failure status and exit
value. Only operations used by the compiled program are imported from
`give`. Text crosses the interface as `externref`. A literal uses a byte
offset and UTF-8 length in one fixed memory of at most 128 pages. Empty
literals still require a memory. The host checks each range against the
initialized bytes, including when the final page is only partly used.

Use `bind(bytes, read, write)` to run a trusted image repeatedly. Supply
the bytes as a Uint8Array or ArrayBuffer for layout and start-section
checks. With an already compiled WebAssembly.Module the host can verify
function types and fixed memory, but cannot recover the initialized
extent or inspect a start section. It blocks import calls during
instantiation. Each read returns a byte or −1 for EOF. Each write consumes
one complete string synchronously. A failed device callback stays a
required I/O failure.

The Node host reports plain, noninteractive streams. Styled writes check
the message and style before writing plain text. `Trim`, `CodePoint`,
`CodePointCount`, `CodePointAt` and half-open text ranges operate on the
host strings. `Length` counts UTF-16 units. Shifts and rotations execute
in Wasm and reject counts outside 0 through 31 with `Bounds`. Grapheme
measurements and display width require a different host capability and
are rejected during compilation.

Run these checks from the repository root.

```sh
dotnet build Experiments/Library -c Release -m:1
dotnet build Experiments/RecordRunner -c Release -m:1
node Experiments/ConsolePortable/contracts.mjs
node Experiments/ConsolePortable/compiled.mjs
```

## Browser and JavaScript WASI adapter limits

Use matching, trusted compiler output. The JS host accepts flat single-main
v1/v4 entry packages with the operations listed in console.js. It checks the
full console contract before delegating ordering, guards and completion to
PlanBrowser. Integer constants, copies and comparisons run in Wasm. JS owns
the scheduler, Unicode, managed text and I/O. The Wasm file needs that host.
The adapter rejects unsupported operations such as wrapping arithmetic,
retained helper calls and narrow integer casts. Browser operation failures
carry slot IDs and messages. The .NET runner supplies typed failure categories.

For a custom JS host, supply read() returning nonempty Uint8Array chunks or
null at EOF, and write(text, attributes). Both callbacks may be asynchronous.
Write must complete before reading an answer. Each invocation owns one input
cursor. Never multiplex concurrent sessions over a shared stream. The CLI
uses synchronous reads and cannot interrupt a blocked read.
