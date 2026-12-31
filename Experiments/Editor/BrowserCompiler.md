# Give browser compiler contract

The playground accepts a `CompilerBackend`. A static site can offer fixed examples
with `prebuilt-wasm` or compile the current editor text with
`self-hosted-compiler-wasm`. The mode tells the caller which behavior to expect.
Keep this distinction visible when reporting test results.

## Interface

```ts
type Program = { url: string; source: string };
type Result = { output: string; diagnostics: string[] };
type Executable = (input: bigint) => Result | Promise<Result>;

interface CompilerBackend {
    readonly mode: "prebuilt-wasm" | "self-hosted-compiler-wasm";
    compile(program: Program): Promise<Executable>;
}

declare class PlaygroundEngine {
    readonly backend: CompilerBackend;
    constructor(backend?: CompilerBackend);
    run(program: Program, raw: string): Promise<Result>;
}
```

The engine defaults to the prebuilt backend. It trims the input, accepts decimal
digits with an optional leading sign and checks the inclusive range
−2147483648 to 2147483647 before calling `compile`. Invalid input produces empty
output and a diagnostic. A valid input becomes a `bigint` when the engine calls
the returned executable. The engine awaits both stages. A thrown or rejected
`Error` supplies the diagnostic message. Other thrown values get a generic
diagnostic.

In prebuilt mode, `url` identifies a compiled example. In compiler mode, use the
exact `source` for that call. A user can edit it without changing `url`.
An executable already handed to the caller must keep its original behavior.
A failed edit must surface a diagnostic and leave earlier executables usable.
Never substitute a saved answer or send source to a compilation service.

These checks cover pure `int main(int n)` programs. Successful calls return a
decimal string and an empty diagnostic list. On a failed call, return empty
output and a useful diagnostic or reject with a descriptive error. In
particular, a checked overflow must not display the payload of a failed
operation as a valid number. See [target selection](../../docs/decisions/0001-compilation.md)
and [execution checks](../../docs/specs/execution.md#target-selection).

At the program loader boundary a success needs a signed 32-bit integer
and a null error. A failure needs a zero payload and a nonempty error.
The worker must include its numeric status. If a loader also supplies a
status alongside its decoded result, the two must agree. Reject a malformed
reply before converting its payload to display text.

## Show a compiler refusal

Use [the browser adapter](browser/compilerBackend.mjs) with a trusted compiler
and its matching program loader. The compiler takes the exact source text.
It returns nonempty bytes and offset `-1` on success. On refusal it returns
empty bytes and the first UTF-16 offset reported by the compiler. The adapter
rejects that compilation with a [CompilerRefusal](browser/compilerDiagnostics.mjs).
Its message works with the engine's existing string diagnostics.

For example, in `int main(int n) { return missing; }`, the compiler points at
`missing` at offset 25, line 1, column 26. A point can also be at the start of
the file or at EOF. The compiler can refuse a valid construct outside the
browser subset. A point alone supplies neither a reason nor a token width.
Keep arity mismatches, loading failures and execution faults separate. Those
outcomes have no verified source location.

An editor can attach a caret before the engine reduces an error to text.
Create one view per textarea. Use it for every edit, including repairs, and
call `dispose()` when the editor closes.

```js
import {createCompilerBackend} from './browser/compilerBackend.mjs';
import {watchDiagnostics} from './browser/compilerDiagnostics.mjs';

const backend = createCompilerBackend(compileSource, loadProgram);
const view = watchDiagnostics(textarea, diagnosticOutput);

const execute = await view.compile(backend, program);
```

Only the current request can return an executable. A refusal or a superseded
request returns `null`. An executable already returned for an earlier snapshot
keeps its behavior. For a caller that handles its own compilation lifecycle,
`view.begin(source)` returns a one-use function for reporting the current
error. That caller must check whether a success is still current.

The point counts UTF-16 units from zero. Lines and columns start at one.
CRLF counts as one line break, as do lone CR and LF. The view verifies the
displayed text before translating the offset to the textarea's LF-normalized
value. It renders a bounded excerpt as plain text and places a collapsed
selection. Missing, fractional, out-of-range and split-character or split-CRLF
offsets leave the selection alone. Input, undo, a new request or disposal
invalidates the previous report. Dispatch an input event for programmatic edits.

An independently packaged backend can report a `CompilerRefusal` from its own
module. The editor checks `matches(source)` and `locationFor(source)` against
the original text. The offset, line and column must agree. A refusal from a
different snapshot is ignored even when its line endings look identical in
the textarea. A plain error message cannot move the caret.

Use `view.cancel()` to stop waiting without closing the editor. An edit,
a replacement request or disposal also cancels pending work. The view
settles the pending call with `null` even if the compiler never replies.
It passes an abort signal to `compileAndRun`. A direct `CompilerBackend`
controls its own execution. The view can ignore a late result but cannot
interrupt synchronous Wasm on the page. Use a dedicated worker for live
compilation and dispose of the backend when its editor closes.

## Run the current edit

Use `view.run` when both compilation and execution are asynchronous. Pass
the same program snapshot as for `compile` and the validated integer as a
`bigint`. Start a new run or call `view.cancel()` when the input changes,
even if the source stays the same.

```js
resultOutput.textContent = '';
const result = await view.run(backend, program, 14n);
if (result) resultOutput.textContent = result.output;
```

An obsolete compilation never starts execution. A late value or fault
cannot replace a more recent result. The view displays current diagnostics
as plain text and returns `null` on failure or cancellation. A result with
both a value and a diagnostic is invalid.

## Load the standalone compiler

For the import-free compiler, keep the compiler image, its text adapter and
the program loader together. A static entry module can export the backend
directly. Resolve the Wasm URL relative to that module so a site can use a
nested path. Serve the image as `application/wasm`.

```js
import {createStandaloneCompiler} from './BrowserWasm.Standalone.mjs';
import {loadProgram} from './playground.mjs';
import {createCompilerBackend} from './browser/compilerBackend.mjs';

const url = new URL('./give-compiler.wasm', import.meta.url);
const image = await WebAssembly.compileStreaming(fetch(url));
export default createCompilerBackend(createStandaloneCompiler(image), loadProgram);
```

The module provides both `run` and `errorOffset`. A host limit, a missing
export or a load failure gives the editor no source point. Report the error
and leave the selection alone. Never retry a failed load with a saved program.

## Use the packaged worker

For a trusted `give.playground.compiler.v1` package, import `compileAndRun`
from the module identified by `compiler.json`. Pass it to the same diagnostic
view. The worker accepts an array of signed 32-bit JavaScript numbers.

```js
const reply = await view.runWorker(compileAndRun, [14]);
if (reply) {
    resultOutput.textContent = String(reply.result.value);
}
```

The view sends the current textarea value, so offsets already count LF
line endings. It cancels work when the source changes, another request starts
or the view closes. A late reply cannot replace a more recent diagnostic.
Only successful runs return a reply. For an active refusal the view shows
the compiler point. For an argument mismatch, checked fault or host failure
it displays the problem without moving the selection. In all these cases
and on cancellation the caller receives `null`. Clear any previous result
and download when the input changes.

## Run the checks

Run from the repository root. The contract tests use Node.js with `node:test`.
The browser checks also need a resolvable `playwright` package and its Chromium
browser. Set `GIVE_CHROMIUM` to use another installed Chromium executable.

```sh
node Experiments/Editor/tests/browser/compilerContract.test.mjs
node Experiments/Editor/tests/browser/compilerDiagnostics.test.mjs
node Experiments/Editor/tests/browser/editorCases.test.cjs
node Experiments/Editor/tests/browser/static.cjs
node Experiments/Editor/tests/browser/static.cjs --backend path/to/bundle/entry.mjs
node Experiments/Editor/tests/browser/static.cjs --live path/to/bundle/backend.mjs
node Experiments/Editor/tests/browser/static.cjs --live path/to/bundle/backend.mjs path/to/compiler-output
node Experiments/Editor/tests/browser/static.cjs --compiler path/to/compiler-output
node Experiments/Editor/tests/browser/static.cjs --standalone path/to/standalone-directory
node Experiments/Editor/tests/browser/static.cjs --worker path/to/worker-package
```

- `compilerContract.test.mjs` uses scripted responses to check the probe. It rejects a
  prebuilt backend claiming source coverage, stale answers, malformed results,
  missing diagnostics and wrapping arithmetic.
- `compilerDiagnostics.test.mjs` checks source points, invalid evidence, the
  editor's UTF-16 convention, stale replies, undo and host failures.
- `static.cjs` without options needs a Release build of
  [the checkout compiler](../Library/). It writes two versions of one project,
  runs `project-plan` and `compile-plan --target wasm`, verifies the model and
  image hashes, and serves the resulting bytes to Chromium. A small test adapter
  checks the import-free numeric `run` export. A truncated image must fail to
  compile. This exercises browser consumption of **compiler output**.
- `--backend` checks **source compilation in the browser**. Supply a trusted
  static bundle. The test entry is an ES module whose default export is a
  `CompilerBackend` instance. This is a test convention. If the package exposes
  a factory, the entry can await that factory and export its result. Keep the
  entry beside the package assets and resolve them relative to the module.
  No prebuilt program is served in this mode.
- `--live` exercises an independently packaged editor backend. Pass the
  default-exporting module from a flat `Experiments/BrowserWasm/pack.mjs`
  bundle. Run once per compiler profile. Use a compiler with nested records,
  Unicode text, loop transfers and bounded tail calls. The check edits one
  document at a fixed URL, verifies both field positions in a nested access
  and EOF, and changes the input during a pending run. It checks that a
  sibling field's division by zero surfaces only when that field is selected,
  recovers after a bounds fault and calls an earlier executable again.
- To replay the compiler's checked examples in the editor, pass the matching
  `-ArtifactsPath` directory after the live backend. Use the worker package
  that reports the actual argument count. The runner joins `sources.json`
  and `cases.json` by program image name and rejects missing or ambiguous
  entries. Only source text and inputs go to the page. It runs every
  one-input call and checks other entry shapes for an arity diagnostic.
  For each refusal it checks the original UTF-16 point and the selection
  after textarea normalization. Values and execution faults must leave
  the selection intact. The replay includes valid Give outside the compiler's
  supported subset, so a refusal is not necessarily a language error.
- `--compiler` uses the self-hosted compiler's verified artifact directory.
  Supply `-BrowserBackend` and `-ArtifactsPath` to the self-hosting
  `WasmCompiler/check.ps1` driver. Use `compiler.wasm`, `offset.wasm`,
  `BrowserWasm.mjs`, `compiler.mjs` and `playground.mjs` from that same build.
  The test serves only these five artifacts alongside the editor and probe
  modules. Chromium compiles edited text, runs the generated programs and
  checks the diagnostic locations and textarea selections directly.
- `--standalone` runs the same checks with a single compiler image. Use
  `WasmCompiler/check.ps1 -Standalone` with `-ArtifactsPath` and the matching
  browser backend. Take `give-compiler.wasm`, `BrowserWasm.Standalone.mjs`
  and `playground.mjs` from that directory.
  The page has no second compiler image. It also checks that an oversized
  edit leaves the selection intact and that the next compilation works.
- `--worker` consumes a verified directory from `PackCompiler.ps1`. It checks
  the two file digests against the descriptor, serves the packaged client and
  worker, and exercises cancellation, a refusal, an argument mismatch, a
  runtime fault and a successful repair. Only use artifacts from a trusted build.

The browser loads a nested site path through Playwright request interception.
Only static GETs are served. The runner supplies JavaScript and
`application/wasm` media types, blocks service workers and rejects unexpected
requests. It needs no live website, credentials or remote compilation endpoint.

The numeric probes start with `return n;` and exercise both signed 32-bit
endpoints. After an edit to `return n * 3 + 7;`, inputs 14, −5 and 0 must give
49, −8 and 7. The maximum input must report overflow. In compiler mode the same
URL then carries `return missing;`, which must fail, followed by a repair.
The original and edited executables must still return 14 and 49 for input 14.
