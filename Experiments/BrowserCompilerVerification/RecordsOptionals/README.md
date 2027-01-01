# Browser compiler record, union, contract and recovery checks

Run from the repository root with .NET 10, Node and npm. This suite uses
the Give compiler and BrowserWasm backend in the working checkout. The
[parent fixture](../README.md) keeps its own pinned compiler revisions.

```sh
export DOTNET_PROCESSOR_COUNT=1
dir=Experiments/BrowserCompilerVerification
npm ci --prefix "$dir" --ignore-scripts --no-audit --no-fund
node "$dir/RecordsOptionals/check.mjs" --managed
```

Use the WebKit and Chromium builds installed for the parent project's
Playwright version or set `WEBKIT_EXECUTABLE_PATH` and
`CHROMIUM_EXECUTABLE_PATH` to compatible Playwright executables. The
command runs each engine in turn and fails if a requested browser can't
start. Add `--node-only` to skip both browsers or `--filter records/chain`
to run cases whose names contain that string. The runner prints a fresh
evidence directory under `tmp/records-optionals/`.

[The corpus](cases.mjs) gives expected outcomes and marks each diagnostic
with `#`. The reference compiler must match the diagnostic code and UTF-16
position or produce the stated results in checked and prepared execution.
The [driver](Reference.cs) independently builds the Give compiler, reopens
its package and emits one standalone Wasm image. With `--managed` it also
runs both Give entries in checked and prepared execution and requires the
same program bytes and offsets as Node. Pass `--compiler path/to/give-compiler.wasm`
to run the supplied build instead. Combining the two options also checks
that the independently built image is byte-identical.

[The worker](worker.mjs) receives source and integer arguments. Playwright
serves the compiler, adapters and test scripts from memory. Node and the
browser workers call the diagnostic export even for successful edits,
validate the import-free programs, compare both exports,
and check that faults have zero payload and trap through `main`. The test
driver compares complete program bytes across engines. These are compiler
and execution checks. They don't exercise the editor or a published site.

The generated depth cases compare both declaration orders. Shared children
exercise layouts up to 512 leaves without a large constructor.
The record cases cover forward helpers, field demand, loop state, copies,
nominal identity and malformed layouts. A chain of multi-result calls
checks that passing a record doesn't expand one call per leaf at each step.
The recovery cases distinguish the presence tag from a demanded payload,
check the first failing field in declaration order and exercise `Resolve`
with forward handlers. They include all five checked failure categories.
Union cases exercise nested switches, one-case tag demand, arm scopes,
inactive payloads and both sides of the case and field count limits.
Layout and contract cases compare structural field selection with explicit
interface claims, inherited field order, validator dependencies, type tests
and the fault observed by a consumer. Identity cases check declared equality
and explicit lossless integer codes, including constructor checks. See the
[language reference](../../DeveloperPreview/Language.md#names-types-and-expressions).

The `composition/` cases nest producers directly inside calls, constructors,
switches, views, validators and recovery expressions. They check both a
selected field and a fault elsewhere in the same record. The widest case
copies a binary tree of 256 leaves, then selects a leaf or completes the
record. An `Attempt` wrapper adds two private results.

Two limits of the reference path affect comparisons here.

- The nine-layer `composition/switch` expression compiles on both paths.
  At twelve layers the C# parser reports `MS2010` for its 64-part expression
  budget. The Give parser accepts that source. See
  [compilation scale](../../../docs/decisions/0002-values.md#compilation-scale).
- The `composition/wide-payload` case reads `Attempt(r8).value` directly.
  Moving the capture to `R8Result Read(R8 v){return Attempt(v);}` leaves
  1,538 activities in the reference plan for `Read`. The reference compiler
  can't split it into 256-activity plans. The standalone compiler emits
  executable bytes for both forms. Only the direct form has a reference
  execution to compare.
