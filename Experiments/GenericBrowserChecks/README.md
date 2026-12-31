# Check Give source in a browser

These checks exercise inference, bounded loops, typed local functions and
the scoped `bool(int)` predicate used by generic array helpers. The same
source goes to the reference compiler and to a browser compiler. Expected
answers, faults, type arguments and source locations are written by hand.
Neither compiler supplies the other's answers.

## Run the reference checks

Use a .NET SDK with the .NET 10 targeting pack and runtime. Run these commands
from the repository root. Choose a new path for the exported cases. Skip
restore when the project and its references have already been restored.

```powershell
$dir = 'Experiments/GenericBrowserChecks'
$runner = "$dir/bin/Release/net10.0/GenericBrowserChecks.dll"
$cases = Join-Path ([IO.Path]::GetTempPath()) ("give-cases-" + [guid]::NewGuid() + ".json")
dotnet restore $dir -m:1
dotnet build $dir -c Release -m:1 --no-restore
dotnet $runner
dotnet $runner --filter function/
dotnet $runner --export $cases
```

The reference check parses a fresh document for each case. It checks the
original text and inferred type arguments at the indicated calls, reopens
the model and runs the samples in checked and prepared modes. An invalid
program must yield the specified diagnostic and exact UTF-16 span with
no package or model. Export writes the inputs and expectations without
invoking a compiler. A successful export alone gives no verification result.

## Run the browser checks

Use Node.js and a resolvable Playwright installation with Chromium. Set
`GIVE_CHROMIUM` to select an installed Chromium executable. The harness
tests need only Node.js. Use trusted local builds for the browser paths.

```powershell
node --test "$dir/oracle.test.cjs"
node "$dir/browser.cjs" ./give-playground.html $cases --filter control/offset
node "$dir/browser.cjs" ./give-playground.html $cases
node "$dir/browser.cjs" ./compiler-output/give-compiler.wasm $cases
node "$dir/browser.cjs" ./tmp/browser-check/bundle $cases
node "$dir/browser.cjs" ./tmp/browser-check/standalone $cases
```

- For the offline page, build the HTML with `Experiments/SelfHosting/WasmCompiler/check.ps1`.
  The runner starts the page's compiler worker in Chromium. Only the source
  and the first argument enter the worker. The runner independently validates
  the returned program's imports, exports, arity, status and value for every
  input. It checks that `main` traps on a fault and repeats the first input
  to expose state left by another call.
- For a standalone compiler, pass the `give-compiler.wasm` produced by
  `check.ps1 -Standalone` with the matching `BrowserWasm.Standalone.mjs`
  and `playground.mjs` beside it. This path loads the compiler directly in
  Chromium, checks that it imports nothing and reuses one instance across
  edits. A success needs program bytes and offset `-1`. A refusal needs
  an empty byte array and a source offset. The emitted program gets the
  same checks as the offline page.
- For the static editor, `Experiments/BrowserIntegration/prepare.mjs` produces
  the `bundle` directory. Use `Experiments/BrowserIntegration/standalone.mjs`
  on that build to produce the `standalone` directory. Pass the directory
  to exercise editor edits. Passing its `give-compiler.wasm` file directly
  exercises the compiler and emitted module exports.
  The runner serves the local artifacts through Playwright interception,
  rejects unexpected requests and requires the self-hosted compiler mode.
  With the shared editor modules it checks the line and UTF-16 column and
  verifies a refusal belongs to the exact source. Earlier bundles expose
  only the offset in a syntax error.
  It edits the source at one URL, checks decimal output or named faults and
  rechecks the previous executable after successful and refused edits.
  This interface exposes the executable and diagnostics.

All three paths run offline. The checks cover the compiler interfaces and execution.
They do not automate editor controls or establish that a compiler can rebuild itself.

## Read the results

Each case has a stable prefix such as `generic/`, `loop/`, `lambda/` or
`function/`. Filtering a browser mutation includes the matching positive
program. An empty selection is an error.

| Result | Meaning |
| --- | --- |
| `executed` | A valid program compiled and every sample produced its expected value or fault. |
| `refused` | The valid neighbor executed and the altered program was rejected at the specified UTF-16 offset. |
| `unsupported` | The browser declined a reference-valid source. |
| `unverified` | Both programs were declined. This cannot establish that the altered operand was checked. |
| `failed` | An invalid edit compiled, an offset differed, a result was wrong or the worker or program failed a check. |

Only executed and verified refusals count as passes. Missing features,
unverified refusals and mismatches all produce a nonzero exit. The browser
reports an offset, so the richer reference diagnostic code and span are
checked separately. For example, `control/forward/argument` replaces the
second argument to `Width` with `true`. A diagnostic on the name `Width`
doesn't locate that argument.

To add a case, start with a small program and explicit samples in
[the corpus](Corpus.cs). For a refusal, use `Bad` to change one unique
substring and delimit the expected diagnostic with two `@` markers.
Adjacent markers denote a zero-width span. Include an unrelated caller
or an equivalent spelling when testing a new inference rule. See the
[language reference](../DeveloperPreview/Language.md),
[local function rules](../ExpressionChecks/Lambdas.md) and
[bootstrap criteria](../../docs/design/005-bootstrap.md).
