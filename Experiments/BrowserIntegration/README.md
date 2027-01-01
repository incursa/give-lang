# Compile edited Give source in a static browser

This fixture connects the [Give compiler](../SelfHosting/WasmCompiler/README.md),
the [WebAssembly value host](../NumericWasmChecks/README.md#browser-compiler-entries)
and the [editor contract](../Editor/BrowserCompiler.md). It tests a single
signed 32-bit integer input and result. The browser loads either two trusted
compiler images with a JavaScript value host or one import-free compiler.
Each accepted edit produces its own import-free program. The page sends
no source to a server.

## Build and verify

Use Node.js, the .NET 10 targeting pack and runtime, and a compatible SDK.
Run from the checkout root. The first command restores the check project
and its references. Skip it if they are already restored. Choose a new
output directory on each run.

```sh
dotnet restore Experiments/NumericWasmChecks -m:1
dotnet build Experiments/NumericWasmChecks -c Release --no-restore -m:1
node Experiments/BrowserIntegration/prepare.mjs tmp/browser-check
node Experiments/BrowserIntegration/check.mjs tmp/browser-check/bundle
node Experiments/NumericWasmChecks/browser.mjs tmp/browser-check/compiler.json --stress
```

The preparation script builds one verified entry package from the Give
sources and emits both `Browser.main` and `Playground.ErrorOffset` from
that package. The last command compares them with checked execution.
Only the files in `bundle` are used by the value-host page. Keep the
intermediate model and the .NET tools outside that directory.

The static directories `bundle`, `standalone` and `bound` each carry
`LICENSE`, `NOTICE` and `Unicode-LICENSE.txt`. Keep these files with
the compiler when copying a directory. The Node checks compare the files
with the [source notices](../../docs/third-party.md).

The numeric conformance suite runs the preparation and Node checks for
the value host. The following extra comparison needs a runtime with
WebAssembly GC and exception handling. Use Node.js 24 or later.

```sh
node Experiments/BrowserIntegration/standalone.mjs tmp/browser-check
node Experiments/BrowserIntegration/compare.mjs tmp/browser-check
```

This builds the [standalone compiler](../NumericWasmChecks/README.md#standalone-browser-compiler)
from the same package. Only `standalone` is needed for that static page.
Its one Wasm file, `give-compiler.wasm`, exports the compiler and error
lookup. The editor and [worker packer](../BrowserWasm/README.md) use that
directory directly. The comparison checks that both paths produce the
same program bytes and UTF-16 offsets.
It also checks that `break` and `continue` skip the right operations, an
unskipped division by zero faults and an earlier program survives later
edits. A text field exercises early returns, UTF-16 length and scalar
indexing. A malformed string, excessive input or a compiler built for the
other host must fail before a new valid request.

The direct compiler comparison also checks delayed optional payloads,
checked overflow, contract failures and the order of recovery. Inspecting
presence must leave a faulty payload unevaluated. A successful operation
must leave a faulty fallback unevaluated.

The tail-call checks exercise simultaneous argument updates beyond the
ordinary call stack and the first overflowing sum. A step away from the
bound and an addition after the call must both fail at the recursive name.
For a missing field, both compiler builds must point to the field name.
Offsets refer to the original UTF-16 input, including comments and CRLF.

The [independent source comparison](../BrowserCompilerVerification/README.md)
also checks those locations against the reference compiler and counts
unsupported programs. It reads the compiler and backend from `HEAD` by
default. Run it from a clean checkout with a matching Release build.
Use `-Filter execution` to isolate the program and fault checks.

```powershell
& ./Experiments/BrowserCompilerVerification/check.ps1 -NoBuild -Engine standalone `
    -Browser $env:GIVE_CHROMIUM
```

## Check the typed binder in the browser

The [single-buffer binder](../SelfHosting/Binding/README.md#single-source-buffer)
and the application compiler are separate Give programs. Build the binder
from the same checkout after preparing `standalone`. Use Playwright and
`GIVE_CHROMIUM` as described below for the last two commands.

```sh
node Experiments/BrowserIntegration/prepare-binding.mjs tmp/browser-check
node Experiments/BrowserIntegration/binding.mjs tmp/browser-check
node Experiments/BrowserIntegration/binding.mjs tmp/browser-check --browser
node Experiments/Editor/tests/browser/static.cjs --backend tmp/browser-check/bound/entry.mjs
```

The `bound` directory is a static editor backend. It loads two import-free
images, `give-binding.wasm` and `give-compiler.wasm`. The default export
from `entry.mjs` implements the editor contract. Its named `compileSource`
export exposes the [binding report](../SelfHosting/Binding/binding.mjs),
stage, program bytes and refusal offset for inspecting a single edit.

Only an accepted binding reaches the emitter. It receives the same source
string. A refusal or incomplete binding returns no program. The tests count
actual submissions to the emitter. They check inferred and explicit generic
calls, a record projected from a generic pair and overflow in the inner
constructor. Conflicting inference must report `GV2084` on the function
name. An incorrect argument to `Id<int>` must report `MS5108` on the argument.
Neither edit reaches emission. A repair must compile in the same session.

The sequence also covers a missing name, an unsupported `Fold` body, a
precondition, a nested record, optional payloads and failure capture.
A clean binding does not imply that the emitter supports the source.

The `binding` directory holds the intermediate models and an independent
test of [BindSource](../SelfHosting/Binding/Source.gv). Keep it outside the
static backend. [BindingProbe.gv](BindingProbe.gv) returns the first
diagnostic offset, `-2` for partial coverage or `-1` for a clean binding.
The raw Wasm status is checked separately.

The independent checks submit each edit to both images and compare each
answer with explicit values, including original UTF-16 offsets after a
supplementary character and CRLF. Nested records exercise projection, a
missing field, a wrong constructor argument and checked overflow. Division
by zero binds and compiles, then faults when called. A malformed UTF-8
buffer must fail at the Wasm boundary and the next source must bind.
The first compiled program must still run after later edits. Additional
binder cases cover a 64-bit integer boundary, text built-ins, optional values,
recoverable errors and named handlers.

## Check the static page

For the browser test, make Playwright and Chromium available as described
in the [editor setup](../Editor/BrowserCompiler.md#run-the-checks). Set
`GIVE_CHROMIUM` to use an installed Chromium executable.

```sh
node Experiments/Editor/tests/browser/static.cjs --backend tmp/browser-check/bundle/entry.mjs
node Experiments/Editor/tests/browser/static.cjs --compiler tmp/browser-check/bundle
node Experiments/Editor/tests/browser/static.cjs --backend tmp/browser-check/standalone/entry.mjs
node Experiments/Editor/tests/browser/static.cjs --standalone tmp/browser-check/standalone
```

Each backend uses the matching compiler loader and the editor’s diagnostic
adapter. The `--backend` checks load the assembled modules as a consumer
would. The `--compiler` and `--standalone` checks cover textarea selections
and stale replies in each profile.
The runner intercepts asset requests and rejects unexpected requests.
It compiles the identity function and then `n * 3 + 7` at the same URL.
Input 14 must still return 14 from the first executable and 49 from the
second after a failed edit and a repair. The Node checks also cover a
supplementary character before a bad name, empty input, a damaged module,
swapped compiler entries, an invalid diagnostic offset, wrong arity,
record updates, overflow and division by zero.

To exercise the packaged worker with the same builds, choose a fresh
destination and set `CHROMIUM` to the browser executable.

```sh
node Experiments/BrowserWasm/pack-checks.mjs tmp/browser-check/bundle tmp/browser-check/standalone
node Experiments/BrowserWasm/pack.mjs --standalone tmp/browser-check/standalone tmp/browser-check/worker
node Experiments/BrowserWasm/browser-test.cjs --standalone tmp/browser-check/worker
```

This is a checkout integration test. It uses the existing Give compiler
subset. The generated program runs without imports in either case. A failed
compilation or execution must never display a numeric answer.
