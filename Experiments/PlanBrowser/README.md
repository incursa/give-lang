# Run a computation plan in JavaScript

Use the same [plan](../Computation/Boundaries.md) and [Wasm module](../PlanWasm/README.md) in Node or a browser. The JS adapter schedules activities and binds host capabilities. Wasm executes integer constants, integer copies, arithmetic and comparisons. The adapter handles selection and managed values, using [the text library](../Text/browser.js) for codecs and text operations. No .NET runtime is needed at execution.

## Try it

From the repository root with the .NET 10 SDK and a current Node release, run `sh Experiments/PlanBrowser/run.sh`. This builds the Library, PlanRunner and PlanWasm tools, writes four JSON/module pairs under `tmp/plan-browser/` and checks the adapter in Node. To repeat the checks in offline headless Chromium and answer both prompts in the embedded Dialogue preview, run `sh Experiments/PlanBrowser/run.sh --browser` with Playwright resolvable by Node and its Chromium installed. Set `CHROMIUM` to use a local executable. The default test needs no npm dependencies.

After building, run this example from the repository root.

```sh
node - <<'JS'
require("./Experiments/Text/browser.js");
require("./Experiments/PlanBrowser/browser.js");
const doc = require("./tmp/plan-browser/stock.json");
const bytes = require("node:fs").readFileSync("tmp/plan-browser/stock.wasm");
const counts = { shelf: 8, basket: 9, overflow: 5 };
runPlan(doc, bytes, "Available", ["shelf", "basket", "overflow"], {
    ReadCount: async key => counts[key]
}).then(report => console.log(report.result)); // 13
JS
```

In a browser, load `Text/browser.js` before `PlanBrowser/browser.js` as ordinary scripts. Pass the parsed document and a `Uint8Array` or `ArrayBuffer` to `globalThis.runPlan`. The adapter has no DOM or network dependency.

## Host contract

`await runPlan(document, wasmBytes, exportName, args, providers, { observe })` resolves to `{ success, result, events, failures }`. The last options object is optional.

- Supply positional arguments and a provider object with an own property for each name after `host.`. Use a function for an ungrouped call and a scope binding for a grouped call. Supply every capability referenced by the selected export, including those under guards. Pure callbacks return synchronously. Read and ordered callbacks can return a value or a promise. Resolve only after completing the promised effect, such as displaying a prompt.
- Use signed 32-bit integers, well-formed JS strings, `Uint8Array` and arrays of strings. Each value is bounded to 1,048,576 bytes or UTF-16 units with at most 65,536 lines. The host copies mutable values across invocation and provider boundaries.
- Use matching trusted artifacts from the same build. Before effects, the adapter checks the selected export's dependencies, typed signatures, ordered links, roots and provider bindings. It requires exactly the integer kernels declared across the document, each with two i32 parameters and one i32 result. Imports, linear memory, tables, globals and start functions are rejected. A preflight error rejects the promise. The checks cannot identify a stale module with matching signatures or prove that providers honor their declarations.
- Each invocation memoizes by activity ID. All roots, including the last ordered step for each resource or resource group, are demanded together. An ordered step demands all its resource predecessors together and waits for them before testing guards. A guard mismatch skips the step and passes permission onward. A failed predecessor blocks it even when the guard would be false. Enabled steps require their serial `after` prerequisites before obtaining input values. A selection demands its condition and only the chosen input.
- The report waits for all admitted work. Failed operations produce a null result and one entry per cause in `failures`, sorted by ID. Independent work can still complete. Ungrouped ordering is local to one invocation. Hosts own provider timeouts and recovery of external effects. There is no automatic cancellation or rollback.

## Share a provider across runs

For a grouped `ordered` import, create one `ResourceScope` per actual receiver and retain it for that receiver’s lifetime. For example, suppose a device has independent left and right sides. An operation that touches both must claim both groups.

```js
function bindDevice(device) {
    const scope = new ResourceScope();
    return {
        Left: scope.bind(["left"], n => device.left(n)),
        Right: scope.bind(["right"], n => device.right(n)),
        Both: scope.bind(["left", "right"], n => device.both(n))
    };
}
```

Call `bindDevice` once and reuse its returned bindings across invocations. Each binding carries the scope’s identity and a snapshot of its group names. A grouped import requires an exact set match with its declaration. Within one invocation, all grouped callbacks for a resource must use the same scope, and distinct resource names must have distinct scopes. Preflight checks even untaken branches. Two receivers using identical group names can proceed independently.

A callback joins the scope queue only after its dependencies and guards permit it to run. A claim takes all its groups together and holds them until the callback settles, including a throw, rejected promise or invalid response. Conflicting requests proceed in arrival order. If `left` is busy and `left + right` is queued, a later `right` waits behind that request. An unrelated group can proceed. A callback failure blocks dependent work in its plan. It releases the groups for other invocations.

This is cooperative exclusion within one JavaScript runtime. It depends on every caller using the same live scope for the device and naming every group it touches. It cannot detect two separate scopes wrapping one device or synchronize independent workers, tabs or processes. The claim covers one callback. A sequence of callbacks can interleave with another invocation. An unresolved promise keeps its claim indefinitely. Awaiting a nested invocation that needs a held group can deadlock.

### Wire format

The document uses the highest version required by any export. Grouped receivers require v2, `Text` requires v3, `Bytes` requires v4 and `Lines` requires `monad.computation.v5`, including empty literals. Otherwise the document uses v1. The browser checks all literal payloads, including unselected exports, before invoking a provider. The [Words producer](../PlanRunner/) supplies a decomposed accent, a NUL, an unused message and an empty result. Integer kernels retain their existing wrapping arithmetic.

A `Lines` activity has type `lines`, form `constant` and canonical Base64 in `bytes`. Each of up to 65,536 strings has a four-byte unsigned little-endian UTF-8 byte count followed by its exact bytes. Each frame must decode independently. No splitting, BOM removal or normalization occurs. The empty list uses `""` and one empty string uses `"AAAAAA=="`. All literal text in UTF-8, raw byte constants and framed lines share a 1 MiB budget per body and 8 MiB per document.

Run `node Experiments/PlanBrowser/checkLines.cjs` from the root to compare the adapter with the Python [viewer](../PlanViewer/). Add `--model` after the PlanWasm Release build to check the .NET reader, and `--browser` for offline Chromium with Playwright.

A grouped activity declares 1–16 distinct case-sensitive ASCII identifiers of at most 200 characters each. Its step has `previous: null` and an ascending, duplicate-free `predecessors` array derived from the latest activity for each claimed group on that resource. Ungrouped activities and steps omit both new fields. One resource cannot mix grouped and ungrouped operations within a plan. Roots begin with the result followed by the remaining distinct ordered tails in ascending order.

## Inspect the trace

Each event has a zero-based `index`, one-based activity `id`, operation `name`, `effect`, `resource` and `kind`. Grouped events include frozen `groups` in declaration order. Waiting in the scope queue emits no event. A provider starts at `start` and settles at `ok` or `failed`. Failures include an error message. A `blocked` event identifies the prerequisite via `reason` and `dependency`. A `skipped` event distinguishes a mismatched guard from unused work. The adapter accounts for unused activities just before `drain`. The drain event uses the result ID and carries overall success. A synchronous `observe(event)` receives frozen events in execution order. If it throws, delivery stops and the invocation rejects after drain.

[Checks](cases.js) use explicit provider gates to demonstrate Stock overlap and serial order, a greeting lookup during Dialogue, and completion of an unused ordered read. [Additional rules](Rules/Checks.msf) cover a skipped middle write, failure across that guard, independent resources, shared values, strict conversion, array isolation and Wasm integer boundaries. Hand-built v2 plans exercise concurrent invocations, compound claims, independent predecessor faults, guarded skips and rejection before effects. The checks exercise particular schedules and failure injections. They do not establish equivalence for all plans or schedules.
