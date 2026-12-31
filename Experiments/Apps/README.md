# Compile and run the applications

To follow a real cancellation from this scheduler through HttpClient and Kestrel, run the [loopback quote](../Remote/README.md). For an asynchronous write that can take effect even when its receipt fails, see the [file experiment](../CommitBoundary/README.md). These are dedicated local test hosts. The ordinary app manifests continue to use modeled providers.

Use the .NET 10 SDK from the repository root. On macOS double-click [try.command](try.command) to build, choose a console program or open the browser gallery. From a shell run the commands below.

```sh
sh Experiments/Apps/build.sh
dotnet tmp/apps/trip/Apps.dll --trace --max-reads 2
dotnet tmp/apps/slow-quote/Apps.dll --trace number=4
dotnet tmp/apps/calculator/Apps.dll
dotnet tmp/apps/quote/Apps.dll --trace number=9
dotnet tmp/apps/shared-quote/Apps.dll --trace review=0
```

Open `tmp/apps/index.html` in a browser with WebAssembly support. The gallery is a self-contained file. Choose a program, enter values, press **Run program** and compare the timeline with **Live source** and **All events**. The console shows each successful write. **Delays, cancellation and failures** can inject errors and model a provider that ignores a stop request. No server is required. Every run uses fresh state.

## Follow a run

Start with Trip cost. Each blue bar tracks a delayed input. The source highlights both the call in `main` and the `read` inside the helper. Stripes show the remaining configured delay. The map tracks host calls by graph occurrence, so two invocations of one helper can have different lifetimes. A call highlight shows work in that helper. It does not measure a thread or stack frame. After the run, scrub the timeline or step through individual events. Replay uses recorded events and never repeats a write.

**Concurrent reads** limits simultaneous delayed providers for one run. The command line accepts `--max-reads 1` through `--max-reads 256` (default 256). Ready delayed reads queue in admission order. Immediate inputs and arithmetic can still progress. Capacity becomes available when a provider settles. Cleanup may still be pending at that point.

Try failing flight with one slot. The remaining independent reads still run. In the serial version the same failure withholds permission for both later calls. Changing the cap affects resource use. Changing `serial` affects program behavior.

For source-level breakpoints, use the [VS Code debugger](../Editor/DEBUGGING.md). For reusable functions, see the [integer library](../Bcl/README.md). The [web host](../Web/README.md) runs these same sources over loopback HTTP.

## Things to try

| Program | Inputs | What to look for |
|---|---|---|
| [Trip cost](../../examples/apps/trip.msf) | All ready, then limit 2 or 1 | Three 1 s lookups yield 550 in roughly 1, 2 or 3 seconds. |
| [Trip cost, serial](../../examples/apps/trip-serial.msf) | All ready | Each lookup waits for the previous one to succeed. Same total in about 3 seconds. |
| [Slow supplier](../../examples/apps/slow-quote.msf) | 4 then 10 units | At 1.2 s the small order yields 48 and releases the 5 s lookup. Ten units require the rate and yield 90 at about 5 s with both calls active. |
| [Calculator](../../examples/apps/calculator.msf) | 6, *, 7 | 42. Try 7 / 0, then 7 + 0. Only the selected operation runs. |
| [Quote](../../examples/apps/quote.msf) | 9 then 10 units | 108 with cancellation, then 90 after waiting for the default rate. |
| [Parallel shipping](../../examples/apps/dashboard.msf) | Defaults | Both reads start before either subtotal. Each subtotal appears independently. Total 84. |
| [Serial shipping](../../examples/apps/dashboard-serial.msf) | Defaults | The second read starts after the first subtotal. Fail standard and compare which writes still happen. |
| [Shared lookup](../../examples/apps/shared-quote.msf) | 4 units, review 1 then 0 | The price is 48 either way. Review 1 keeps the rate alive. Review 0 releases it once that decision arrives. At 10 units the price itself requires the lookup. |

Use Enter for console defaults, or Q to exit. The calculator accepts either an operator symbol or a menu number at the interactive prompt. Its operation codes in batch mode are 1 add, 2 subtract, 3 multiply, 4 divide and 5 remainder. Arithmetic uses signed 32-bit integers. Overflow wraps, division truncates toward zero and remainder follows the dividend. Division and remainder by zero report a failure. These examples use whole dollars and simulated reads. They do not validate business inputs.

## Build a single app

```sh
dotnet run -c Release --project Experiments/Apps -- build examples/apps/quote.msf tmp/my-quote
dotnet tmp/my-quote/Apps.dll
dotnet tmp/my-quote/Apps.dll --json number=10 remote=9
dotnet tmp/my-quote/Apps.dll --trace number=4 --ignore-cancel remote --fail remote
```

Use a dedicated output directory. The build replaces files with the same names. Copy the directory together to run with a .NET 10 runtime, or copy just index.html for the browser. Run only trusted compiled programs. The file hash catches a mismatched DLL and is not a signature.

The browser uses Web Crypto to check the embedded Wasm against the package's SHA-256 digest before instantiation. Open the generated file locally or use a secure context that supports Web Crypto. Rebuild the page if the digest is missing or mismatched. The digest checks for an accidental mix-up. Only open pages from a trusted source.

Before any provider starts, the browser checks the graph's operations, earlier dependencies, read and write bindings, cancellation restrictions and single unguarded result. It snapshots the scheduling fields so event callbacks can't change a run in progress. Calls require three signed 32-bit integers. A trap reports the node index and stops the run.

The browser checks the embedded Wasm before running the graph. An app has a single function type and exports only `eval(i32, i32, i32) -> i32`. It has no imports, memory, tables, globals or start function. The host supplies a zero-based occurrence index and two integer operands. Out-of-range indices return zero, just as in CIL. The host decides when an occurrence is permitted to run and reports failed operations. Keep the graph and module together because signature checks cannot detect a different program with the same interface.

Run `dotnet Experiments/Apps/bin/Release/net10.0/Apps.dll test` for graph checks. After building the gallery, run `node Experiments/Apps/wasm.cjs` to check the browser boundary and `node Experiments/Apps/parity.cjs` to compare packaged CIL and Wasm runs.

The directory contains the compiled app.dll and app.wasm, a graph and manifest in app.json, the .NET console host Apps.dll and its dependencies, and the standalone page. The two emitters compile operations for each graph position. Each host uses the graph to schedule those operations, supply the selected inputs, perform I/O and account for failures. The browser uses a small JavaScript runtime. Wasm alone has no console or timer imports.

With the project built, the following commands also work.

```sh
host=Experiments/Apps/bin/Release/net10.0/Apps.dll
dotnet "$host" run examples/apps/calculator.msf left=-7 op=4 right=3
dotnet "$host" exec tmp/apps/dashboard --trace --fail standard
dotnet "$host" gallery tmp/pair.html examples/apps/dashboard.msf examples/apps/dashboard-serial.msf
```

Any option or assignment uses defaults for omitted inputs and bypasses prompts. Text mode exits 2 on a failed scope. JSON mode exits 0 for a recorded run, including a program failure. Check success, result and events separately. Invalid commands and build errors exit 1. A publish event reports an available result. A later failure remains observable. Drain means every attempted provider has settled.

## Create a program

Pair a typed file with a same-stem .app.json file. The compiler accepts integer arithmetic in variable initializers, scalar returns and conditional returns. Parentheses and the usual operator precedence apply. Bind calls to variables before using their values in arithmetic. Unary minus applies to literals. The limit is 64 binary operators and parentheses groups combined per expression.

```csharp
int main()
{
    var count = read(input.items);
    var price = (count + 2) * 5;
    var shown = write(output.total, price);
    return shown;
}
```

```json
{
  "title": "Packing cost",
  "description": "Add two spare items at five dollars each.",
  "inputs": [{ "name": "items", "label": "Item count", "value": 6 }],
  "outputs": { "total": "Cost" }
}
```

In a typed program, `input.items` identifies the manifest resource. The new local is `count`. Similarly `output.total` identifies a destination. The qualifiers have this meaning only in the resource argument. The older bare spelling still works. Hover over either resource in the editor to see which host supplies or receives the value.

The experimental console library collects signed integers in manifest order before starting the graph. Each read binds one declared resource. Optional choices are displayed as one-based menu entries. Outputs map write resources to labels. A write returns the value shown. Apps support one scalar result, up to 256 expanded operations, disjoint input and output names, and no opaque effects.

## When can a read stop?

The [supplier manifest](../../examples/apps/slow-quote.app.json) defines a simulated five-second lookup.

```json
{ "name": "remote", "label": "Supplier rate per unit ($)", "value": 8, "provider": "timer", "delayMs": 5000 }
```

`delayMs` is 0 through 10000. A positive delay on a timer defaults to cancelable. Set `"cancelable": false` to keep it alive. An unspecified provider or an explicit `"provider": "external"` defaults to retaining the read. Opt in only if the provider can honor abandonment safely. **Host policy** shows the resolved flags. The current hosts simulate all inputs. A production adapter would have to establish where stopping is safe, especially around a commit or an irreversible submission.

The host checks both provider permission and remaining demand. Only isolated delayed reads qualify. Data, selected outputs, possible failures, effects and success requirements can keep a read alive. A queued read that loses its last consumer can end as `unused before start`. An active read receives a cooperative request. A request does not undo effects. Try ignoring cancellation and failing remote together. The result can publish early and the scope can still fail later. Cleanup and all started providers must settle before drain. There is no timeout for an uncooperative provider. The reference and simulator retain their in-memory resource model.

## Verification

```sh
sh Experiments/Apps/build.sh
host="$PWD/Experiments/Apps/bin/Release/net10.0/Apps.dll"
dotnet "$host" test
node Experiments/Apps/parity.cjs
bash Experiments/SpecAttest/Apps/run.sh --self-test
bash Experiments/SpecAttest/Apps/run.sh "$host" > tmp/apps.evidence.json
bash Experiments/SpecAttest/Scheduling/run.sh --self-test
bash Experiments/SpecAttest/Scheduling/run.sh "$host" > tmp/scheduling.evidence.json
```

For an optional Chromium check with a local browser, set `CHROMIUM_PATH` to its executable. From the repository root run

```sh
npm install --prefix tmp/browser --no-save playwright-core@1.59.1
NODE_PATH="$PWD/tmp/browser/node_modules" node Experiments/Apps/gallery.cjs
```

Node runs the browser scheduler and generated Wasm alongside the packaged .NET programs. See the [compiled apps](../SpecAttest/Apps/README.md) and [scheduling](../SpecAttest/Scheduling/README.md) checks for the Python prerequisites and expected results.
