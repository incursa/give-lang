# Recursion and generic helper comparisons

Run from the repository root with the .NET 10 SDK, Node 24 or later and
a fresh output directory. Use the parent project's pinned Playwright client
with local browsers. The harness doesn't install browsers or open a Safari profile.

- On macOS, use Swift for system WebKit. Chromium runs through Playwright.
- On other systems, use Playwright for both WebKit and Chromium. Set
  `WEBKIT_EXECUTABLE_PATH` and `CHROMIUM_EXECUTABLE_PATH` for nondefault
  browser locations. `GIVE_CHROMIUM` takes precedence for this comparison.

Both engines must complete the same worker checks. A missing executable
fails the browser run. Report the host and engines when sharing results.

```sh
export DOTNET_PROCESSOR_COUNT=1
export GIVE_CHROMIUM=/path/to/chrome-headless-shell
dir=Experiments/BrowserCompilerVerification
npm ci --prefix "$dir" --ignore-scripts --no-audit --no-fund
dotnet build Experiments/NumericWasmChecks -c Release -m:1 -p:RestoreDisableParallel=true
mkdir -p tmp
node Experiments/BrowserIntegration/prepare.mjs tmp/recursive
node Experiments/BrowserIntegration/standalone.mjs tmp/recursive
node "$dir/RecursionGenerics/check.mjs" tmp/recursive --managed
```

Use `--managed` to reopen the compiler package and run both Give entries
in checked and prepared execution. Their program bytes and refusal offsets
must agree with Node. Omit this flag for a faster run. Append `--node-only`
to skip both browsers. Rebuild
the two [browser compilers](../../BrowserIntegration/README.md) in a fresh
directory after changing their Give sources. Rebuild NumericWasmChecks too
after changing the reference compiler or the Wasm target.

To cover the JavaScript package adapter as well, use standalone artifacts
from the shared self-hosting check. The same fixture exercises its digit
and integer Wasm kernels. Run from the root with the environment and
dependencies above.

```sh
pwsh -NoProfile -File Experiments/SelfHosting/WasmCompiler/check.ps1 \
  -NoBuild -Standalone -ArtifactsPath tmp/recursive-shared
node "$dir/RecursionGenerics/check.mjs" tmp/recursive-shared --managed
```

[Cases](cases.mjs) supply original source, argument lists and independent
answers. The [reference driver](Reference.csx) reopens each Give package,
checks both prepared and checked execution and returns the first located
diagnostic for invalid input. The `#` in a refusal marks the expected
UTF-16 position and is removed before compilation. The browser API reports
an offset only. The harness checks diagnostic codes on the reference side.

Node runs the standalone compiler and the two-entry compiler with its value
host. WebKit and Chromium each run the standalone compiler in a
dedicated offline worker. The worker receives the input cases without
answers. Every emitted program must validate without imports, expose only
`run` and `main`, match the reference values and fault statuses and trap
from `main` on a fault. Compare all Wasm compilers' program bytes and
recheck a saved result and a fresh compile after the refusals.

[Bounded calls](../../DeveloperPreview/Language.md#finish-with-a-bounded-call)
include simultaneous argument exchange, checked strides and accumulators,
guard faults, changes to unused arguments and calls beyond the native stack.
Mutual and non-tail calls must fail, including in unreachable declarations.
The reported call must close the cycle. This fixture checks behavior on the
given inputs. It doesn't measure scheduling or host iteration budgets.

The generic cases exercise explicit and inferred calls to private helpers
with one or two type parameters. They cover nested products, repeated
specializations, forwarding with a fixed scalar, helper calls inside tail
loops, and faults in selected and discarded arguments. A failed `Require`
must report status 4 before any fault in the payload. Tests check direct
failure, `Attempt`, and `Recover`. Equality and conversion tests cover
both a scalar and a record declaring the corresponding field. Check unused
helpers too. An open body cannot assume a concrete type just because every
caller supplies it.

Record helpers exercise both directions of substitution. A caller can
infer `T` from a `Cell<T>` input, and a helper can build a `Cell<T>`
result. The tests check nominal identity, fixed slots, metadata and
discarded faults. A second call can infer the entire constructed
record from the previous result, including through a forwarding helper.
No separate declaration or explicit specialization has to supply the layout.

Typed locals cover both open and closed applications. The parser must
handle adjacent closing angles in `Cell<Cell<int>>` and keep comparisons
and shifts in expressions. Invalid annotations, conflicting names and
incompatible initializers have separate source positions.
