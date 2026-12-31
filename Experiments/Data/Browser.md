# Browser host for mixed data graphs

Build an application from the repository root with the .NET 10 SDK.

```sh
dotnet run -c Release --project Experiments/Data -- build Experiments/Data/examples/quote.msf tmp/quote
```

Load [Text/browser.js](../Text/browser.js) before [Data/browser.js](browser.js). Use the matching compiler-generated `app.wasm` and `app.json` from the same build. The host validates scheduling fields but cannot establish that an arbitrary module implements the graph. Use trusted packages. The [offline Lab](../DataLab/README.md) embeds the scripts and packages in one HTML file.

With the Wasm bytes in an ArrayBuffer or Uint8Array and the parsed JSON in `manifest`, run the graph as follows.

```js
const report = await globalThis.runData(wasmBytes, manifest.graph, "4", {
    demand: "prefetch",
    rate: "13",
    delay: 900,
    fail: false,
    observe(event) { console.log(event.index, event.kind, event.id); }
});
if (report.success) console.log(report.result);
```

## Demand and completion

| `demand` | Admission policy | Quote for four units with a slow supplier |
| --- | --- | --- |
| `deferred` (default) | Start only definitely required work. | Skip the read and publish 48. |
| `prefetch` | Also start eligible reads and safe operations with a possible consumer. Fallible conversions wait for definite demand. | Publish 48 and request a stop if the read is still pending. |
| `eager` | Require every enabled operation to settle through drain. | Publish 48 and await the read. A supplier fault fails the run. |

Every mode respects branch guards and serial prerequisites. A skipped predecessor satisfies a serial edge. The edge requires settlement without pinning its value. A selection consumes only its predicate and chosen operand. Values with possible consumers remain available until the decision resolves.

The promise resolves after drain with `{ result, success, events, peakLive }`. Check `success` separately from `result`. A published string survives a later failure. A missing result is null. Invalid setup or malformed source input rejects the promise. The source and provider outputs must be valid UTF-16 strings within the [text limits](../Text/README.md).

## Providers and observation

The built-in provider uses a local timer. Every resource returns `rate` (default `"13"`) after `delay` (integer milliseconds from 0 to 60000, default 900). Set `fail` to true to inject a fault. Zero-delay completion can precede a stop request.

A custom `read(resource, signal, onStop)` replaces the timer. Return a string or a promise for one. Optionally register one cleanup callback synchronously via `onStop(callback)`. To acknowledge a stop, reject with the exact `signal.reason`. Other failures remain observable. The host awaits both the read and any invoked cleanup callback. A provider that never settles can prevent drain.

The synchronous `observe(event)` callback receives frozen events with zero-based `index`, `kind`, slot `id`, nullable `preview` and `error`, and `live`. A thrown observer error stops further callbacks and rejects the promise after cleanup. The Lab derives human-readable reasons and direct dependencies from the event prefix and graph. Previews may contain application data.

Slot 0 holds the source. An `ok` event counts the new value before unused operands are released. Eager work can retain operands across publication. The final `drain` has zero live slots. `peakLive` measures the maximum slot count. Heap usage can differ. Independent providers may finish in different orders.

## Verify

Run `node Experiments/Data/browser-test.cjs` for CLI and Node parity. Add `--browser` with Playwright and Chromium installed for offline browser parity. To verify the Lab's event explanations and replay, run `sh Experiments/DataLab/build.sh` followed by `node Experiments/DataLab/browser-test.cjs`.
