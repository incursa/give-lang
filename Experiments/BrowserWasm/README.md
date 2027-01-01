# Give source in a browser worker

[BrowserCompiler](backend.mjs) implements the playground's `CompilerBackend`
contract for a single `int main(int)`. It compiles the supplied source in the
browser and runs the emitted module there. It never fetches the example URL,
sends source to a compiler service or substitutes a prebuilt result.

## Build the static files

Choose one compiler profile when packaging. Each profile runs the Give
compiler in WebAssembly. A missing or incompatible file stops the build or
the worker. The host never retries with a different profile.

Use a trusted build of the Give browser compiler and matching JavaScript
modules. The compiler checks need the self-hosting `WasmCompiler` sources,
its Release Library and a Library source directory with the `BrowserWasm`
target. In a checkout with both components, run these commands from the
root with PowerShell and Node 24 or later. Choose new output directories.

### Standalone compiler

Use the compiler driver's `-Standalone` option to build both profiles.
The import-free compiler needs Wasm GC and exception handling. Only
`give-compiler.wasm` and `BrowserWasm.Standalone.mjs` are needed from the
check directory to package it.

```powershell
$artifacts = 'tmp/compiler-output'
$singleBundle = 'tmp/browser-single'
& ./Experiments/SelfHosting/WasmCompiler/check.ps1 -NoBuild -Standalone -BrowserBackend ./Experiments/Library -ArtifactsPath $artifacts
node Experiments/BrowserWasm/compare.mjs $artifacts --standalone
node Experiments/BrowserWasm/pack.mjs --standalone $artifacts $singleBundle
```

### Compiler with a value host

For this profile use the same check directory or run the compiler driver
without `-Standalone`. The packer uses `compiler.wasm`, `offset.wasm`,
`compiler.mjs` and `BrowserWasm.mjs`. The two Wasm files contain the
compiler and its error-location entry.

```powershell
$bundle = 'tmp/browser-backend'
node Experiments/BrowserWasm/compare.mjs $artifacts
node Experiments/BrowserWasm/pack.mjs $artifacts $bundle
```

### Serve the selected bundle

The [packer](pack.mjs) checks a valid program and the offset of a syntax
error before creating a bundle. It refuses existing output directories.
Serve only the chosen bundle as same-origin static files. Keep the check
directory private. The browser needs a secure context, module workers,
Web Crypto and WebAssembly. Serve `.mjs` as JavaScript and `.wasm` as
`application/wasm`.

Keep `LICENSE`, `NOTICE` and `Unicode-LICENSE.txt` with either profile
when copying or distributing a bundle. The packer reads these files from
the [Give checkout](../../docs/third-party.md). The worker loads only
the compiler code and images.

## Connect the playground

Pass the default export of the packaged `backend.mjs` to the site's existing
engine. Resolve the module at its static location so the adjacent worker,
modules and images stay together. For example, in a page with
`PlaygroundEngine` in scope, use the following code.

```js
const {default: backend} = await import("./browser-single/backend.mjs");
const engine = new PlaygroundEngine(backend);
const program = {url: "", source: "int main(int n) { return n * 6; }"};
const answer = await engine.run(program, "7");
// {output: "42", diagnostics: []}
```

The [declarations](backend.d.mts) describe the structural interface. The
mode is `self-hosted-compiler-wasm`. The engine checks signed decimal text.
The returned callable takes one `bigint` in the signed 32-bit range. It returns
a decimal string on success and empty output with a diagnostic on a Give
fault. Host and compiler errors reject with an `Error` for the engine to report.
A compiler refusal rejects with a `SyntaxError`. Its `locationFor(source)`
method returns a frozen point with a zero-based UTF-16 `offset` and
one-based `line` and `column`. Passing a different source returns `null`.
CRLF counts as one line break. A tab counts as one code unit and a
supplementary character counts as two. EOF is a valid point. An offset
inside CRLF or a surrogate pair is a host error with no caret.
The diagnostic can name a short identifier, punctuation or a Unicode
code point at that position. For example, `U+0000` identifies a NUL
without printing a control character.

The worker sends the offset and any diagnostic details. The caller validates
both ends of the span against the submitted source. When using the backend directly, a text
editor can map it to a textarea after checking the edit is still current.

```js
const point = error.locationFor?.(source);
if (point && currentEdit === submittedEdit && editor.value === source.replace(/\r\n?/g, "\n")) {
    const caret = source.slice(0, point.offset).replace(/\r\n/g, "\n").length;
    editor.setSelectionRange(caret, caret);
}
```

The site engine receives the location and explanation in the error message.
For structured markers, catch the refusal from `backend.compile(program)`
before converting the error to a string. `diagnosticFor(source)` returns a
frozen `{code, message, end}` or `null` for a stale edit or offset-only build.
Use the same source snapshot and line endings that Monaco compiled.
Check the model version as well, since undo can restore the same text.

```js
const point = error.locationFor?.(source);
const detail = error.diagnosticFor?.(source);
if (point && detail && model.getVersionId() === submittedVersion && model.getValue() === source) {
    const start = model.getPositionAt(point.offset);
    const end = model.getPositionAt(detail.end);
    monaco.editor.setModelMarkers(model, "give", [{
        severity: monaco.MarkerSeverity.Error, source: "Give",
        code: detail.code, message: detail.message,
        startLineNumber: start.lineNumber, startColumn: start.column,
        endLineNumber: end.lineNumber, endColumn: end.column
    }]);
}
```

Use the same marker for the Problems panel. Clear markers for the current
edit after successful compilation.

### Standalone diagnostic ABI

Use `give-compiler.wasm` with its matching `BrowserWasm.Standalone.mjs`.
The adapter returns `{bytes, offset: -1}` on success. A refusal returns
empty `bytes`, an `offset` and, when available, `diagnostic: {code, message, end}`.
Older modules and the value host still support the offset-only response.
Older loaders that enforce an exact export list need the updated loader.

For direct Wasm calls, write valid UTF-8 at byte zero of `memory`.
Each function takes the UTF-8 byte count as an i32 and returns two i32s
`[status, payload]`. A nonzero status or trap is a compiler failure.
Discard the payload in that case.

- `run(n)` returns the program byte count. Copy those bytes from zero.
  Zero bytes means refusal and leaves the input intact.
- `errorOffset(n)` leaves the input intact and returns the first UTF-16
  offset or `-1` on success.
- `diagnostic(n)` returns zero bytes for valid source. On refusal it
  replaces the start of memory with one UTF-8 record of the returned byte
  length, without a terminator. Copy it before another call. Supply the
  source again before reusing the entry points.

The record is `start width code message`. Split on the first three ASCII
spaces. Start and width are unsigned decimal counts of UTF-16 code units.
The span is `[start, start + width)`. Width zero denotes a point, including
EOF. The code is `GB` and three digits. The message is printable ASCII
plain text. The adapter accepts at most 512 bytes per record. For example,
`154 3 GB401 Fractional literals are not supported by the browser compiler. Use integer arithmetic.`
marks all of `0.1`. Codes identify browser compiler diagnostics independently
of the reference frontend. GB1xx covers lexical and syntax errors, GB2xx
names and declarations, GB3xx types and GB4xx compiler limitations.

Use a separate `new BrowserCompiler()` per independent editor. A new compile
cancels outstanding worker requests. The most recent successful source can
be reused when only the input changes. Callables keep their own bytes across
edits, refusals and worker restarts. Call `backend.dispose()` when leaving
the editor. Requests run until completion or cancellation by default. Pass a
positive `timeoutMs` to set a deadline. A timeout terminates the worker.
The next request starts another one.

A compile or run reply stays cancellable until it is delivered. Closing
the editor in that interval discards the reply and clears the cache.
The worker exchanges complete programs in private, fixed-size buffers.
Each call transfers its own copy. A shared or resizable buffer, partial view,
duplicate reply or message with conflicting result fields invalidates the
worker. Outstanding calls fail together. A valid source refusal or checked
program fault leaves the worker available for the next edit.

A compiler trap, invalid refusal offset or malformed module discards the
worker. The failed request reports the problem without placing a caret or
retrying the edit. A later compile starts a fresh compiler of the selected
profile. Already compiled programs can still run without loading compiler
assets. A program trap ends only that invocation.

## Boundaries

- Before downloading Wasm, the worker checks the profile, adapter exports,
  file list, lengths and digest format in `assets.mjs`. It keeps those
  values and the selected adapters for the entire load. It fetches only the
  selected profile's one or two same-origin files and refuses redirects.
  Serve each image as a complete HTTP 200 response. A partial response,
  an HTML route, an interrupted read or a digest failure identifies the
  affected file. A failure cancels any other download for that compiler.
  The worker checks the length of the decoded stream even if the host
  compresses it or omits `Content-Length`. It verifies each SHA-256 digest
  before binding the compiler.
  A digest catches file mismatches. It does not authenticate the publisher.
  The JavaScript adapters are trusted code.
- The [image checks](image.mjs) reject start functions and verify each
  compiler's fixed private function table and its initialization. Each
  producer takes and returns one reference, `anyref` for the standalone
  compiler or `externref` for the value host. The standalone emitter can
  share producer bodies. The first use of each body follows declaration
  order, and later slots can refer back to a checked body. The host rejects
  skipped producers and references to the public wrappers. The value host
  assigns one body per slot and checks imported primitive names and
  signatures. Both entries
  take text. The compiler returns bytes and the diagnostic entry returns
  an int.
- The standalone compiler has no imports. It exports `memory`, `run`,
  `errorOffset` and optionally [`diagnostic`](#standalone-diagnostic-abi). The unshared memory
  starts at 16 pages (1 MiB) and grows to hold the UTF-8 source.
  Data segments must be passive. The compiler can store a wide integer
  in a private struct with one immutable `i64` field. Compiler status
  is separate from the emitted program's status.
- Programs without stored values need no memory. For literal-only images, the host accepts
  one fixed private memory and a single active data segment at offset zero.
  The number of pages must be the minimum needed for that segment. Each
  literal has two little-endian i32 counts followed by i32 Unicode scalars.
  Both the UTF-16 length and scalar count must agree with the data. The host
  checks every record before creating an instance.
- The shared compiler stores computed text, byte windows and array versions in
  a private growable memory. Its only global is a mutable i32 allocation pointer.
  It starts on the first 16-byte boundary after the validated literal pool,
  or at 16 with one page if there are no literals. Each run resets the pointer.
- For Wasm GC sequence images the host accepts one private
  array of mutable i64 cells at type index zero. A private function can
  take or return a nullable reference to that type. The compiler copies
  a sequence before any update. The host checks the layout and signatures.
- The emitted program must have no imports, table or start function.
  The only exports are `run(i32) -> (i32, i32)` and
  `main(i32) -> i32`. Each invocation creates a fresh instance and calls
  `run`. If both exports agree on a different number of integer inputs,
  the host reports the count and asks for `int main(int)`. It never
  supplies a missing input or drops an extra one. Inconsistent signatures
  identify the actual Wasm entries instead.
- Both the worker and the page check each result. The status must be
  zero for success or one of the five Give fault codes. A fault requires
  a zero payload. Status 5 displays `InvalidValue`, the same name the
  [standalone runner](../SelfHosting/WasmCompiler/playground.mjs) gives
  an invalid character cast. For example, `(char)55296` would produce a
  surrogate. The next valid input can run on the same compiled program.
  A trap, an unknown status or a malformed payload is a
  host error. The prebuilt numeric `run(i64) -> (i32, i64)` interface
  belongs to a separate host.
- The standalone adapter encodes the full source in private memory. It grows
  the window by whole pages as needed and reacquires the view after growth.
  The signed byte length must leave room for the decoded length field.
  The compiler checks the current window before reading any source bytes.
  Host memory and Wasm array capacity can still limit compilation.
  The paired compiler uses the value host's ordinary Give text limit.
  The worker accepts 8 MiB per compiler image and 1 MiB per emitted program.

## Verify

```powershell
node --test --test-concurrency=1 Experiments/BrowserWasm/contracts.test.mjs Experiments/BrowserWasm/backend.test.mjs Experiments/BrowserWasm/assets.test.mjs
node Experiments/BrowserWasm/browser-test.cjs $bundle
```

The [browser checks](browser-test.cjs) use Playwright. Chromium is the
default. Set `NODE_PATH` and `CHROMIUM` if needed. With Playwright's WebKit
installed, put `--webkit` first to select it. To exercise the actual engine, pass
the site's read-only `src/lib/engine.ts` as `$siteEngineTs`. Append the
compiler check directory to run its reference cases through the engine.
With both profiles available, run the following checks.

```powershell
node Experiments/BrowserWasm/pack-checks.mjs $artifacts
node Experiments/BrowserWasm/browser-test.cjs $bundle $siteEngineTs $artifacts
node Experiments/BrowserWasm/browser-test.cjs --standalone $singleBundle $siteEngineTs $artifacts
```

For a compiler with `Require`, `Attempt`, `Recover` and `Optional`, add
`--outcomes` before the bundle path. This runs retained programs after
two refused edits. It checks the distinction between an uncaught fault
and its integer code, lazy recovery, absent text, record fields and
Unicode text. With reference cases it also requires a checked contract
fault through the playground engine.

```powershell
node Experiments/BrowserWasm/browser-test.cjs --standalone --outcomes $singleBundle $siteEngineTs $artifacts
node Experiments/BrowserWasm/browser-test.cjs --outcomes $bundle $siteEngineTs $artifacts
```

To compare the packaged worker directly with the checkout's compiler checks,
pass `--cases` in place of the site engine. Supply the matching directory from
`WasmCompiler/check.ps1 -Standalone -ArtifactsPath`. Each browser receives
the original source and arguments. The driver keeps the reference results
and refusal offsets outside the page.

```powershell
node Experiments/BrowserWasm/browser-test.cjs --standalone $singleBundle --cases $artifacts
node Experiments/BrowserWasm/browser-test.cjs --webkit --standalone $singleBundle --cases $artifacts
node Experiments/BrowserWasm/browser-test.cjs --webkit $bundle --cases $artifacts
```

[The position comparison](positions.mjs) compiles the driver's rejected
edits with both profiles. It inserts tabs, comments, mixed line endings,
combining sequences and supplementary characters. Each refusal must move
by the prefix's UTF-16 length. Both compilers must then compile the
original identity program again. The checks also cover emoji sequences
and escaped text inside expressions, line breaks in comments and edits
at the source limit. Pass the editor's diagnostics module
as a second argument to compare its points and run its
`watchDiagnostics` handler. Each refusal must set the expected caret
only for the current edit, even after undo restores the same text.

```powershell
node Experiments/BrowserWasm/positions.mjs $artifacts
node Experiments/BrowserWasm/positions.mjs $artifacts ./Experiments/Editor/browser/compilerDiagnostics.mjs
```

### Compare source positions, checked execution and CIL

Run the [reference check](reference.ps1) with both compiler images and
an existing Release build of the Library. The script compiles only its
[comparison driver](Reference.cs) with the installed SDK. Choose a new
output directory. Supply `-EditorDiagnostics` to include the editor check.

```powershell
& ./Experiments/BrowserWasm/reference.ps1 -ArtifactsPath $artifacts -OutputPath tmp/browser-reference
```

The script runs `positions.mjs` with `--points` to save the test sources
and their coordinates outside the bundle. It checks original and
LF-normalized positions in both directions with `SourceText`. It also
tests line boundaries, combining characters and the source length limit.
The driver selects `main` in the parsed namespace, including qualified
names. For a refused edit it checks the first package diagnostic against
the file, line and column. A missing import and an inaccessible entry
produce package errors without coordinates. The driver checks the exact
message and the position of the import keyword or entry name in the
syntax tree. It counts those errors and edits accepted by the package
compiler separately. Adding trivia must preserve the package decision
and move the original offset by the prefix length.

For every accepted program, the driver reopens the package and compares
checked and prepared entry execution with the Wasm test cases. For each
one-input program, it also reopens the scalar plan and compares the
checked scalar result, numeric CIL and Console CIL with the same cases.
Each path must match both status and payload. The report counts CIL
calls separately and lists the reasons a target refused a model.
Unexpected emission failures and source position differences fail the
run after the other comparisons finish. The driver identifies each
affected program or edit. These test assemblies are never served to
the browser.

### Check packaging and browser behavior

The [download tests](assets.test.mjs) cover compressed responses, read
errors, malformed length headers and cancellation of the other image.
The [packaging checks](pack-checks.mjs) verify the notices in both profiles,
reject missing and mixed artifacts and leave existing output directories intact.
The harness intercepts requests for all files and rejects unexpected requests.
A loopback socket supplies only the redirect probe because WebKit cannot
synthesize an HTTP 302 through Playwright. It checks edits, arithmetic faults, source locations, broken
manifests, redirects, damaged assets, an infinite Wasm loop and recovery.
The editor's independent
`tests/browser/static.cjs --backend <bundle>/backend.mjs` probe also accepts
this bundle. Pass `--live` in place of `--backend` to exercise successive
edits, overlapping inputs and retained calls. The [comparison](compare.mjs) checks emitted bytes, results,
fault categories and source offsets against the compiler's reference cases.
