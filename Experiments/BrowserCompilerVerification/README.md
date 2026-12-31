# Browser compiler verification

This fixture compiles new Give programs from text through the Give compiler application and the reference compiler. It checks both against [the language rules](../DeveloperPreview/Language.md), including checked intermediate arithmetic, selected inputs, nominal records and fault order. See [bootstrap evidence](../../docs/design/005-bootstrap.md), [composition](../../docs/specs/composition.md) and [execution](../../docs/specs/execution.md).

## Run

Use Git, tar, PowerShell, an SDK with the .NET 10 targeting pack and runtime, npm, Node and a browser with Wasm GC, exception handling, multi-value results, bulk memory, workers and gzip streams. The runner accepts a Chromium executable path or installed Playwright browsers. It never installs browsers during a check.

Run from the root of a clean Git checkout. The reference compiler, ConsoleWasm and PlanWasm come from the working tree. By default, the [runner](check.ps1) reads the compiler and backend from the same commit (`HEAD`) for every filter. A single-commit clone is enough.

To compare versions, pass a full commit ID from your clone to either or both options. `-CompilerRevision` selects the Give compiler, adapters, entry driver and page. `-BackendRevision` selects the BrowserWasm backend, transfer adapter and value host. Use trusted commits because the runner builds and runs their code.

The [macOS results](MacParity.md), [paired edits](EditParity.md), [option and result cases](OptionalParity.md) and [composition checks](CompositionParity.md) record earlier runs. The commit IDs in those reports predate the public history. Results can change with the compiler.

Run the full comparison with a local Chromium browser.

```powershell
$dir = 'Experiments/BrowserCompilerVerification'
$browser = 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
npm ci --prefix $dir --ignore-scripts --no-audit --no-fund
dotnet restore "$dir/BrowserCompilerVerification.csproj" --disable-parallel -m:1
& "$dir/check.ps1" -Engine standalone -Browser $browser
```

The default build uses Release, one worker and `--no-restore`. Supply the same `--artifacts-path` to restore and `-ArtifactsPath` to the runner when using a separate artifact directory. Choose a location where .NET can load assemblies. Use `-NoBuild` with matching binaries. Each run prints a fresh evidence directory under the system temporary path.

## Choose the compiler engine

The runner builds the selected backend and entry driver against the checkout's model and runtime assemblies. It caches the driver by target and both revisions.

- `-Engine standalone` is the default. One import-free module exposes `memory`, `run` and `errorOffset`. The adapter transfers strict UTF-8 input and copies the result. The tests send malformed UTF-8 directly to both exports and check the fixed memory size, input bounds and invalid UTF-16.
- `-Engine wasm` uses two Wasm modules to compile source and compute diagnostic offsets. A JavaScript host implements storage and value operations. The page contains no package interpreter.
- `-Engine package` separately checks the committed JavaScript adapter with the reopened compiler package, PlanWasm integer kernels and a ConsoleWasm signed digit. Only the compiler snapshot is required.
- `-Engine both` runs the two-entry Wasm and package comparisons in sequence against the same input cases. Each has a separate offline page and browser profile.
- `-Engine all` adds the import-free compiler to that comparison. One reopened model supplies all three engines. The runner checks each selected engine and reports any failures.

Each engine runs in Node and the browser. There is no fallback between modes. Use `-Filter` to limit the cases.

| Filter | What it checks |
| --- | --- |
| `all` | Runs the shared cases and the reserved-name regression. |
| `parity` | Adds bounded calls, nested records, generic helpers, optionals and shifted diagnostic positions. Tests every editor caret and both standalone compiler exports directly in each selected browser. |
| `edits` | Pairs each invalid source with a valid repair. Checks the repaired value and downloaded bytes in the same editor. Lists repairs still outside the compiler subset. |
| `optionals` | Checks optional demand, record capture, recursive calls, all five fault labels and downloads. |
| `composition` | Combines two-parameter helpers, record equality, checked conversions, bounded calls, optional demand and record capture. |
| `forwarding` | Isolates two unexpected acceptances of implicit calls between open helpers. Fails at `d2ca7db`. |
| `wrappers` | Checks generic arguments and public signatures against private helpers and projected payloads. Fails at `d2ca7db`. |
| `layouts` | Checks implicit private calls returning applied records against explicit types and other sources of layout information. [Twelve edits](LayoutParity.md) fail at `fb36abc`. |
| `shared` | Runs execution, diagnostics and deployment. Recompiles the first source after the invalid edits. |
| `execution` | Compares bytes, both exports, editor state, downloads and the loader's input checks. |
| `diagnostics` | Checks syntax and semantic errors, the offset suite and the language suites. |
| `language` | Runs all six language suites, including their negative cases. |
| `recursion` | Checks bounded tail calls, argument demand, simultaneous updates, overflow and invalid recursion. |
| `records` | Checks nested nominal fields, snapshots, skipped faults and incorrect member access. |
| `generics` | Checks explicit and inferred calls, open and closed parameters, nested type arguments, two-parameter records and incorrect substitutions. |
| `collections` | Checks immutable arrays, index bounds, replacement, traversal and incorrect element types. |
| `integers` | Checks signed endpoints, conversion to `int` and the location of implicit narrowing errors. |
| `outcomes` | Checks optional values, recovery, requirements and scalar and record attempts. |
| `offsets` | Checks the five diagnostic groups, their trivia variants, repairs and editor selections. |
| `reserved` | Requires both compilers to reject a helper named `Sum`. |
| `deployment` | Checks whether the compiler itself can use the Console Wasm target. No browser is required. |

```powershell
& "$dir/check.ps1" -NoBuild -Engine both -Browser $browser
& "$dir/check.ps1" -NoBuild -Filter execution -Browser $browser
& "$dir/check.ps1" -NoBuild -Filter diagnostics -Browser $browser
& "$dir/check.ps1" -NoBuild -Filter offsets -Browser $browser -RequireParity
& "$dir/check.ps1" -NoBuild -Filter language -Engine all -Browser $browser
& "$dir/check.ps1" -NoBuild -Filter recursion -Browser $browser -RequireParity
& "$dir/check.ps1" -NoBuild -Filter outcomes -Browser $browser -RequireParity
& "$dir/check.ps1" -NoBuild -Filter reserved -Browser $browser
& "$dir/check.ps1" -NoBuild -Filter deployment
```

Use `-NodeOnly` in place of `-Browser` for a host-only check. The runner reports browser coverage as untested in that mode. A requested browser that cannot start is a failure.

Add `-RequireParity` to fail on any diagnostic offset difference or refusal of a reference-valid program. The selected hosts still run so that the evidence includes checked and prepared execution, Node and the browser when requested. Without the switch, a known subset difference must match the specific marker in the case. A new location, an unexpected module or a failed repair still fails the command.

## Language coverage

[Language.cs](Language.cs) pairs small executable controls with examples from the [source reference](../DeveloperPreview/Language.md). The reference runs every valid input through checked and prepared execution, including inputs the Give compiler can't emit yet. Call expectations cover the value or the first demanded fault. A skipped division by zero must stay dormant. An asserted index fault or arithmetic overflow must still trap through `main`.

An unmarked valid source must compile. On a valid source, `#` marks the only permitted position for a subset refusal. Once that source emits bytes, both hosts automatically validate and execute the new image against every call. Remove the marker when making that capability mandatory. For invalid programs, the reference must report the specified code at `#`. The optional `^` allows one earlier rejection in a subset. Neither compiler may emit a program for these cases.

The generic controls pass `Parcel<int>` to a concrete helper and `Parcel<T>` to an open helper. The calls have the same answers. Tests for `Parcel<bool>` in an integer position and two unrelated records with the same fields check that a shared layout doesn't erase a nominal type. A conditional helper also chooses between a possible division fault and a possible bounds fault.

The report counts calls checked in the reference separately from programs emitted and executed by the hosts. A subset refusal doesn't count as an executed case. Use `-RequireParity` for a strict comparison when qualifying a new compiler revision.

## Optional values and recovery

[Outcomes.cs](Outcomes.cs) checks when Give must evaluate a condition or payload. An absent optional value exposes its default. The presence tag alone never forces a bad payload. `Require` checks the condition first. `Recover` runs the fallback only for a recoverable failure. Capturing a failure with `Attempt` must leave the original producer's behavior unchanged.

An unknown name in `Recover(n,absent)` is a binding error even when the fallback stays dormant. The reference points at `Recover`. The suite also records a refusal at `absent` as a distinct offset. Adding a comment and a line break moves only the latter. A repaired edit uses `n+1` as the unused fallback and returns the maximum integer without overflowing.

For [record publication](../LanguageChecks/RecordPublication.md), paired constructors reverse two failing fields. The first one in declaration order determines the observed code. A successful requirement can still leave sibling fields unused. Recovery of a record checks the whole result, even when the caller projects just the first field. Reading a failed record result's value produces a contract fault.

| Program status | Required observation |
| --- | --- |
| 0 | Both exports return the expected integer value. |
| 1 | Arithmetic overflow |
| 2 | Division by zero |
| 3 | Bounds failure |
| 4 | Contract failure |

For every failure, `run` returns the status and a zero payload. `main` traps. Checks on the public loader and offline worker also verify the diagnostic name. The editor must display `Contract` and retain the downloadable program after a failed requirement. Transfer errors from the compiler itself have a separate status contract.

## Diagnostic positions

[Offsets.cs](Offsets.cs) marks the reference token with `#` and the earlier Give token with `^`. Both markers are removed before compilation. Return types, missing fields and wrong nominal arguments require exact matches. Their earlier positions only determine where to insert trivia. The two range errors also allow a refusal at the literal in the regular run. Each case varies the surrounding trivia in four ways. A comment containing a supplementary character and a combining mark moves both tokens. A second comment and line break move only the later token. A mixed-ending variant applies both edits. These changes distinguish UTF-16 counting errors from the choice of which token to highlight.

| Invalid source | Reference position | Earlier Give position | Repair |
| --- | --- | --- | --- |
| `return n>1;` in an integer function | `n` | `return` | Replace `>` with `+` |
| `P(n).lost` | `lost` | `P` | Read the declared field `x` |
| `Read(B(n))` when `Read` requires `A` | `B` | `Read` | Construct the required nominal type |
| `n + 2147483648` | `n` | Literal | Use `2147483647` |
| `n + -2147483649` | `n` | Minus sign | Use `-2147483648` |

For each variant the reference must reject the marked token with the expected code, line and column. A decimal integer that doesn't fit `int` can still be a valid `long`. For `n + 2147483648` and `n + -2147483649`, the reference reports `MS5109` at the start of the expression because the return type is `int`. Rejecting the literal alone highlights a different token. The `integers` suite moves the literal to the left, returns it directly and tests local assignment and conditional expressions. The positive controls add explicit `(int)` conversions, checking both representable answers and overflow.

The raw compiler, Node adapter and browser worker use the original text. The editor normalizes line endings, so its displayed offset and both selection endpoints are checked against the normalized prefix. The next edit repairs one token and must publish the correct downloadable bytes. A matched refusal in the host log means the host reproduced the checked Give result. Only the separate reference-offset count measures location parity.

Use `-Browser webkit`, `-Browser chromium` or `-Browser both` for installed Playwright builds. The last option runs the browsers in sequence on the same page. By default the page opens from a file. Add `-InterceptPage` to serve that file once as an HTTPS document through Playwright. The browser stays offline. Unexpected requests fail the check.

Use `-RequireParity` to fail on any reference offset difference or refusal of a reference-valid program. The hosts still run. Without it, only the historical differences marked in the corpus are allowed. Unexpected compiler output, a different refusal point, a missing trap or a failed browser check always fails the command.

The expanded filters run both the worker and the page thread in standalone and two-entry Wasm mode. The latter loads the selected value host and invokes the two Wasm entries separately. Each browser report includes the input normalization, reference position, expected and displayed Give offsets, selection endpoints and download state for every observed edit under `editor.locations`. The `composition` filter also records six identical requests in each of two fresh workers under `repeats`.

## What the comparisons establish

1. [Corpus.cs](Corpus.cs) supplies inputs and expected results. The product cases check the exact product before adding the third argument. Reassignment checks cover prior values, dormant faults and simultaneous field rotation through a record-returning helper. Scoped loops exercise negative starts, skipped iterations, independent branch locals and faults in demanded bounds. Text cases separate UTF-16 diagnostic positions from Unicode scalar indexing. The quotient identity and primitive remainder differ for `int.MinValue` and `-1`. Both checked and prepared reference execution must match each answer.
2. [Program.cs](Program.cs) builds the Give application, reopens the model and passes the original source to `Browser.main` and `Playground.ErrorOffset`. Checked and prepared execution must agree on every byte and offset. No reference syntax, binding or generated code is passed to Give.
3. [verify.mjs](verify.mjs) feeds original text to the selected compiler in Node. In two-entry Wasm mode it checks the signatures, rejects swapped and truncated modules and exercises the frame budget, text size limit and invalid UTF-16. [browser.mjs](browser.mjs) bundles the page from the selected snapshot, opens it offline and sends text and arguments to its worker. The browser receives no reference answers. It must reproduce the entire module or the expected refusal. The editor checks include cancelling an in-flight request, rejecting invalid arguments and comparing the downloaded bytes after another edit.
4. Both engines validate the emitted images, require zero imports and exactly two functions, and execute all inputs. `run` must return the exact status and value. Faults require a zero payload and a trap from `main`. Mutations substitute an earlier edit's valid image and remove an expected trap. Both must be detected.
5. A rejection requires empty output and a specific offset. In an invalid case, `#` marks the first reference diagnostic and `^` marks an optional different Give location. Only the reference supplies a code. A `#` in a valid case marks a known refusal on a compiler missing that feature. An accepted program must pass every call. The worker sees the original text. The editor check permits only the same text or HTML newline normalization, then verifies the displayed offset and both ends of the selection.

The deployment probe exposes just `Browser.main(string) -> bytes` and asks the Console target to compile that package. The Console entry requires an integer result. The probe checks the exact refusal and absence of output. This restriction is specific to the Console route. A change to support this signature needs a positive standalone test.

## Reserved name control

```give
namespace Trial;
int Sum(int a,int b){return a+b;}
public int main(){return Sum(7,3);}
```

The reference reserves `Sum` and reports `MS5103`. The regression requires rejection at the declaration. If the subset accepts this source, the test reports the emitted byte count and the worker's observed result. Changing the helper to `CombineTerms` keeps the ordinary arithmetic and arity cases independent of this name collision.
