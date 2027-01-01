# Give playground packages

Use the [browser compiler](#compile-edited-give-source) to build edits locally, or
[Booklet](#run-the-prebuilt-booklet) for a fixed program with nine saved orders.

## Compile edited Give source

For an editor, use the worker from a trusted build of the
[Give browser compiler](../SelfHosting/WasmCompiler/README.md).
Give parses the source, checks its supported subset and writes a new Wasm
program. The standalone worker runs a single import-free compiler with
`memory`, `run` and `errorOffset` exports. JavaScript transfers the source and
reads the result. The compiler emits a separate, import-free Wasm program.

The same packager accepts two other builds. The BrowserWasm pair uses a
JavaScript value host with separate compiler and diagnostic images. The
older package adapter evaluates the Give compiler model in JavaScript
with two Wasm helpers.

### Build and check the compiler package

Use a current Node.js, PowerShell and the .NET 10 SDK. From the repository
root, restore the Library and build the offline compiler page. The build
uses the [BrowserWasm backend](../Library/BrowserWasm.cs) by default.
Omit `-Standalone` when building the pair.

```powershell
dotnet restore ./Experiments/Library/Library.csproj
$page = Join-Path ([IO.Path]::GetTempPath()) ("give-" + [guid]::NewGuid() + ".html")
$artifacts = "$page.artifacts"
& ./Experiments/SelfHosting/WasmCompiler/check.ps1 -Standalone -Page $page -ArtifactsPath $artifacts
```

Choose a new directory under an existing parent.
Use only a trusted build. Verification runs the page's worker as code in Node.
A hash can detect changed bytes but cannot establish the publisher's identity.

```powershell
$tools = 'Experiments/PlaygroundPackage'
$dest = Join-Path ([IO.Path]::GetTempPath()) ("compiler-" + [guid]::NewGuid())
& "$tools/PackCompiler.ps1" -Page $page -BrowserArtifacts $artifacts -Destination $dest
node "$tools/check-compiler.mjs" $dest $page
$env:GIVE_COMPILER_PAGE = $page
$env:GIVE_BROWSER_ARTIFACTS = $artifacts
node --test --test-concurrency=1 "$tools/test-compiler.mjs"
node "$tools/browser-compiler.mjs" '/path/to/chromium' $dest $page
```

On Windows, set `GIVE_COMPILER_TEST_ROOT` to a short existing local directory
if the temporary drive is slow or the extracted archive would exceed the
path limit. This only changes where the packaging tests create fixtures.
Set `GIVE_COMPILER_TEST_SHELL` to the PowerShell executable to test a
specific installation, such as `pwsh` on Windows.

To verify the direct API against every case from the same producer run,
pass its evidence directory as the last argument. This requires a package
built with `-BrowserArtifacts`.

```powershell
node --test --test-concurrency=1 "$tools/test-client.mjs" "$tools/test-replay.mjs"
node "$tools/check-compiler.mjs" $dest $page $artifacts
node "$tools/browser-compiler.mjs" '/path/to/chromium' $dest $page $artifacts
```

To check more than one browser, add `--also '/path/to/another/browser'`.
The browser command verifies the package in Node once, then serves the
same verified bytes and reference cases to each browser in turn. Each
browser gets its own profile, loopback server and request checks.

Both checks compile each source from `sources.json`, compare emitted bytes
or the exact UTF-16 refusal offset, then replay `cases.json` through the
generated programs. They check the returned value or fault and the behavior
of the trapping `main` export. The browser also sends every edit through
`compileAndRun`. It verifies every refusal and checks the returned bytes
and one call for each distinct status of each program. A single program
can fail a requirement on one input and divide by zero on another.
The reference files stay in the test harness.
The corpus must include success, overflow, division by zero and bounds
checks. Both checkers also verify any contract failures in the reference
set. Output filenames must be distinct even on a case-insensitive drive.
A passing result establishes agreement for the supplied cases.

To hand off a ZIP instead of a folder, pass `-Archive` with a new filename.
The archive has the same files at the same relative paths. Extract it
to a new directory and run the same checker against the original page.
Use the packaging sources that built the ZIP. The checker compares
the shipped ES module and all three notice files with that checkout.

Keep `LICENSE`, `NOTICE` and `Unicode-LICENSE.txt` beside `compiler.json`
in every distribution. These files cover the compiler, including its
embedded Unicode data. They do not change the executable URLs or digests.
The [offline page](#use-the-compiler-offline) embeds the same texts under
**Licenses and notices** so it can travel alone.

```powershell
& "$tools/PackCompiler.ps1" -Page $page -BrowserArtifacts $artifacts -Archive "$dest.zip"
```

Omit `-BrowserArtifacts` and leave `GIVE_BROWSER_ARTIFACTS` unset for a
worker-only package. This also accepts a trusted page from the
older adapter. With `-BrowserArtifacts` the worker's entry point selects
one runtime from the build directory. It never falls back to a different
compiler if a file is missing. A mismatched host, changed image or adapter
page fails the request.

| Page | Extra field in `compiler.json` | Files in the runtime directory |
| --- | --- | --- |
| Standalone | `standaloneWasm` | `BrowserWasm.Standalone.mjs`, `give-compiler.wasm`, `playground.mjs` |
| Pair | `browserWasm` | `BrowserWasm.mjs`, `compiler.mjs`, `compiler.wasm`, `offset.wasm`, `playground.mjs` |

Each runtime field contains a relative directory `url` and a `sha256`
map keyed by exact filename. Only the selected runtime ships. Keep build
drivers, models and test outputs out of the served folder.

To repackage offline, use the original trusted HTML with the extracted
runtime directory as `-BrowserArtifacts`. The same packager and ZIP
implementation can reproduce the archive with the same client and notices.
The runtime files alone can't supply the original worker.

```powershell
$info = Get-Content -Raw -LiteralPath "$dest/compiler.json" | ConvertFrom-Json
$runtime = if ($info.standaloneWasm) { $info.standaloneWasm } else { $info.browserWasm }
if (!$runtime) { throw 'This package contains only the worker and client.' }
$assets = Join-Path $dest $runtime.url
& "$tools/PackCompiler.ps1" -Page $page -BrowserArtifacts $assets -Archive "$dest.repacked.zip"
```

The packager copies the dedicated worker script byte for byte. It checks
the page, client and worker digests, compiles a program, reopens its bytes,
checks a rejection and runs an edit before publishing the directory.
A missing, ambiguous or unbuilt worker, damaged module or failed compilation
stops publication.

### Use the compiler offline

For a single file that opens directly from disk, keep the original
`$page` from the producer. It embeds the entire compiler and creates a
local worker. Open it with networking disabled, run an example, then edit
the source. A successful edit provides a fresh program download. A refused
edit removes the old download and selects the diagnostic position. Changing
the source while the worker is busy cancels that request.

The ZIP is for a static host. Extract the files before serving them, even
when developing on loopback. A browser can block module imports and worker
requests across local `file:` URLs.

### Use the package in a browser

Copy the whole output directory to a trusted same-origin static path such as
`./compiler/`. Serve `compiler.json` as `application/json` and the JavaScript
files as `text/javascript`. Serve `.wasm` files as `application/wasm`.
Use a browser with dedicated workers and gzip `DecompressionStream`.
The standalone compiler needs WebAssembly GC, exception handling, bulk
memory and multi-value results. Allow same-origin workers and Wasm compilation.
This route uses a static worker URL and needs no Blob worker or .NET runtime.

```js
const response = await fetch("./compiler/compiler.json");
if (!response.ok) throw new Error("Can't load the Give compiler.");
const info = await response.json();
if (info.schema !== "give.playground.compiler.v1") throw new Error("Unknown compiler package.");
const {compileAndRun} = await import(new URL(info.module, response.url).href);
const source = "int main(int n) { return n * 7; }";
const output = await compileAndRun(source, [6]);
// output.result.value is 42. Save output.bytes as program.wasm.
```

The manifest records the original page SHA-256 and the two delivered
files' relative URLs and SHA-256 digests. The directory name hashes the
client and worker hex digests followed by the optional asset digests in
ordinal filename order. Revalidate `compiler.json` and keep older directories
available while pages still reference them. When updating the compiler,
rebuild the entire package so the worker, program loader and ES module
agree on which execution statuses the compiler can emit.

Use a single file with an integer `main` and signed 32-bit integer inputs.
The supported language subset depends on the producer. For example, the
standalone compiler accepts local bindings, records, counted loops and
Unicode text. This interface takes JavaScript numbers. The Booklet sample
below uses a different ABI.

| Worker reply | What to show |
| --- | --- |
| `{bytes, result}` | `bytes` is the emitted module. For status 0 use `result.value`. For statuses 1 through 5 show `result.error` as `Overflow`, `DivisionByZero`, `Bounds`, `Contract` or `InvalidValue` respectively. |
| `{offset}` | Invalid or unsupported source at a UTF-16 offset. Zero is valid. |
| `{arity}` | Supply this many arguments. |

A checked fault carries the emitted bytes and a zero value. For example,
with a compiler that supports `Require`, running
`int main(int n){return Require(n>0,42/n);}` with `[0]` returns status 4
(`Contract`). The failed requirement prevents the division. Running the
same program with `[2]` succeeds with 21.

Clear any old download when the source changes. Each `compileAndRun`
starts a fresh worker and terminates it when the request settles.
Pass `{signal: controller.signal, timeoutMs: 20000}` as the third argument
to cancel a superseded edit and set a deadline. Omit `timeoutMs` to run
without a deadline. Aborting rejects with `signal.reason`. A deadline rejects with
`TimeoutError`. Invalid arguments, worker failures and malformed replies
also reject the promise. A missing worker or an out-of-range offset has
no verified diagnostic location. If using the raw worker URL instead, post
`{source, args}`, handle `{problem}` in addition to the replies above and
terminate the worker yourself.

### Compile before choosing arguments

Use the direct API in a dedicated worker to compile once and supply
different arguments later. These examples use the same `response`, `info`
and `source` as above. For a standalone package, fetch the compiler once.

```js
if (!info.standaloneWasm) throw new Error("Expected a standalone compiler.");
const base = new URL(info.standaloneWasm.url, response.url);
const {createStandaloneCompiler} = await import(new URL("BrowserWasm.Standalone.mjs", base));
const {loadProgram} = await import(new URL("playground.mjs", base));
const module = await WebAssembly.compileStreaming(fetch(new URL("give-compiler.wasm", base)));
const compile = createStandaloneCompiler(module);
const {bytes, offset} = compile(source);
if (offset !== -1) throw new Error("Check the source at UTF-16 offset " + offset);
const program = await loadProgram(bytes);
const result = program.evaluate(6); // {status: 0, value: 42, error: null}
```

For the pair, use `info.browserWasm` and its matching host and loaders.

```js
const base = new URL(info.browserWasm.url, response.url);
const load = name => import(new URL(name, base));
async function image(name) {
    const result = await fetch(new URL(name, base));
    if (!result.ok) throw new Error("Can't load " + name);
    return new Uint8Array(await result.arrayBuffer());
}
const {instantiateBrowserWasm} = await load("BrowserWasm.mjs");
const {createWasmCompiler} = await load("compiler.mjs");
const {loadProgram} = await load("playground.mjs");
const compile = createWasmCompiler(instantiateBrowserWasm,
    await image("compiler.wasm"), await image("offset.wasm"));
const {bytes, offset} = compile(source);
if (offset !== -1) throw new Error("Check the source at UTF-16 offset " + offset);
const program = await loadProgram(bytes);
// Read program.arity before collecting inputs. program.evaluate(6).value is 42.
```

The packager compares each decompressed image with its original and
checks the host and loaders against the worker. In either example,
a refusal returns empty bytes and a UTF-16 offset. A transfer failure
such as invalid Unicode throws. Keep these separate from execution faults.

The browser check serves the package and test harness on loopback. The
optional corpus is a separate test response and never ships in the ZIP.
The page allows same-origin scripts, workers and fetches. The worker's
own content security policy allows Wasm compilation and blocks network
requests. The check also rejects unexpected requests to the server.
If the browser cannot use a mapped temporary drive for its cache, set
`GIVE_BROWSER_PROFILE_ROOT` to an existing local directory. The check creates
a fresh profile under it and removes that profile on exit.
It compiles a record and an edit, reopens the downloaded program and
checks faults, rejection offsets and argument count. It also exercises
cancellation, a missing worker, an incorrect worker MIME type, a malformed
reply, timeout and recovery. One test cancels immediately. Another waits
for a test worker to acknowledge the edit, then checks the caller's abort
reason. Substitute workers run at separate test URLs.
The page and the compiler sources stay out of the delivered directory.
See [ADR 0001](../../docs/decisions/0001-compilation.md) and
[ADR 0006](../../docs/decisions/0006-evidence.md) for the distinction between
a hosted compiler, the program it emits and a full bootstrap.

## Run the prebuilt Booklet

[Booklet](Booklet/program.json) is a ready-to-serve example for the playground's
`prebuilt-wasm` backend. A 14-page order uses 48 sheets. The
[example source](../../examples/print/Booklet.gv) checks that the page count
is positive and reports overflow for an order that needs too many sheets.

### Use the static files

Copy the **whole** `Booklet` directory. Serve `program.json` and `api.json` as
`application/json` and the binary as `application/wasm`. The directory can
live below any URL prefix. Resolve the module relative to the descriptor
before passing the program to the playground.

```js
const response = await fetch("./Booklet/program.json");
if (!response.ok) throw new Error("Could not load the Give example.");
const program = await response.json();
program.url = new URL(program.url, response.url).href;
const result = await engine.run(program, "14");
```

With a `PlaygroundEngine` using its prebuilt backend, expect output `"48"` and
no diagnostics. Try `"0"` for `Contract`, `"715827881"` for `Overflow`, then
`"14"` again. These [saved orders](../../examples/print/Booklet.gv.tests.json)
include the largest accepted page count.

- `program.json` contains the displayed `source` and relative `url`. The source
  is public text. Editing that field alone cannot change the compiled program.
- `<image SHA-256>/GiveNumeric.wasm` is the import-free module. The image digest
  in the URL keeps different binaries distinct in a cache keyed by URL.
- The adjacent `api.json` is the compiler's unchanged `give.compilation.v1`
  description, including the plan and image digests. The module exports
  `run(i64) -> (i32, i64)`. The playground passes one signed 32-bit integer
  as a JavaScript `BigInt` and uses the payload only for status zero.

The browser downloads a compiled example. This package contains no compiler,
server, .NET runtime or Console host. It needs no permission to execute a
checkout command. Keep old digest directories available while clients still
reference their URLs.

### Package a saved project

Use a restored checkout, the .NET 10 SDK or a compatible SDK, PowerShell
and a current Node.js with `Response`, `WebAssembly.compileStreaming` and
`node:test`. From the checkout root run the following in PowerShell.

```powershell
dotnet build Experiments/Library -c Release --no-restore -m:1
$tools = 'Experiments/PlaygroundPackage'
$out = Join-Path ([IO.Path]::GetTempPath()) ('booklet-' + [guid]::NewGuid())
& "$tools/Pack.ps1" -Source examples/print/Booklet.gv -Destination $out
node "$tools/check.cjs" $out examples/print/Booklet.gv
```

Choose a new directory under an existing parent. The packager takes a
snapshot of the saved source and its adjacent `give.project.v3` manifest,
then invokes `project-plan` and `compile-plan --target wasm` on the Release
library driver. This follows [ADR 0001](../../docs/decisions/0001-compilation.md).
The example must compile to the numeric `int main(int)` shape. The packager
checks the source, plan and image before moving the staged folder into place.
A missing file, rejected project or incompatible entry leaves no package.
An existing output is never replaced.

Change `Job(pages, 12)` to `Job(pages, 10)` in a copy of the project.
Build into another new directory. The result for 14 becomes `"40"` and
the old URL still identifies the 48-sheet module.

### Verify the artifact

```sh
node Experiments/PlaygroundPackage/check.cjs
node --test --test-concurrency=1 Experiments/PlaygroundPackage/test.cjs
node Experiments/PlaygroundPackage/browser.cjs "/path/to/chromium"
```

With no arguments the checker uses the bundled Booklet and the repository's
LF source text. For a fresh package use `check.cjs DIRECTORY SOURCE.gv`
to verify the exact displayed source, including line endings. Add a saved
`PLAN.json` as a third argument to compare its bytes to the compiler's plan
digest. Without that file the checker only validates the plan digest's form.
The hashes check consistency. They do not establish who made a package.

The Node tests build positive and negative examples in temporary directories.
The browser test accepts a Chromium or Edge executable. It serves just the
test page, descriptor and module on loopback under a nested path, uses a
disposable headless profile and checks all nine orders with streaming fetch.
The test page and server stay outside the packaged files.
