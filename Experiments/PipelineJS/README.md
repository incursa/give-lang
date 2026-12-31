# Give pipelines, fixed segments and packets in JavaScript and WebAssembly

Run a [record pipeline](../Computation/PipelinePlan.cs) or [segment plan](../Computation/SegmentPlan.cs) against stable bytes in Node or a browser. Both execution paths are standalone and require no .NET runtime, network, third-party packages or build tools. The default path interprets integer graphs in JavaScript. The optional Wasm path compiles them in memory when reading the plan.

## Run

From the repository root with a current Node release, choose either command.

```sh
node Experiments/PipelineJS/run.cjs PLAN INPUT
node Experiments/PipelineJS/run.cjs --wasm PLAN INPUT
```

The CLI validates the entire plan before opening the input. It emits one JSON array with integers encoded as decimal strings. For example, the [LogScan](../../Benchmarks/LogScan/) plan applied to `200 ok\n404\n500\n599` returns `["1","1","2"]`. Segment output is an array of index/value pairs. Failures write a diagnostic to stderr and exit 1 without publishing partial results. Incorrect argument count exits 2.

In a browser, load `pipeline.js` as an ordinary script. Supply the original UTF-8 plan bytes and input as `Uint8Array` values. The original bytes allow duplicate keys and numeric token spelling to be checked. Each returned synchronous function can process multiple inputs independently.

```js
const interpret = GivePipeline.read(planBytes);
const compiled = GivePipeline.read(planBytes, { wasm: true });
const input = new TextEncoder().encode("200 ok\n404\n500\n599");
const result = compiled(input); // [1n, 1n, 2n] for LogScan
const json = JSON.stringify(result, (_, v) => typeof v === "bigint" ? String(v) : v);
```

## Ordered record pipelines

- **v1** uses `monad.pipeline.v1`, a predicate in `filter` or null, and one `map`. It drains the input.
- **v2** uses `monad.pipeline.v2` with `stages` and `take` in place of those fields. Each stage contains `kind` equal to `"map"` or `"filter"` and a closed integer map document in `body`. Supply 1–32 stages in execution order, including at least one map.
- **v3** uses `monad.pipeline.v3` and adds the required field `arithmetic` to **each** stage, including filters. Its value is `"wrap-i32"` or `"checked-i32"`. Earlier schemas reject this field and always wrap.

The ordered [record contracts](../RecordBcl/README.md) support `Lines.NextBlock`, `Lines.NextLine`, minimum 1 and either `Http.Status` or `Numbers.Int32`. These operations are also available by name in `GivePipeline.operations`. Each sum or histogram counter is a checked signed 64-bit `BigInt`. Histograms have 1–65,536 bins and reject invalid indices.

## Fixed byte segments in v1

This complete document sums consecutive pairs of unsigned bytes. With input bytes `00 ff 01 02 03`, it returns `[["0","255"],["1","3"]]`. The final byte is never demanded because two segments have survived. Changing `take` to null makes that short tail an error.

```json
{
  "schema": "give.segments.v1",
  "contract": "Give.Segments.Fixed.v1",
  "ownership": "borrowed-call",
  "tail": "reject-demanded",
  "width": 2,
  "reduction": "sumBytes",
  "predicate": null,
  "stages": [],
  "take": 2,
  "output": "indexed"
}
```

Each v1 segment has 1–1,048,576 bytes. Use `sumBytes` with a null predicate, or `countWhere` with a closed integer graph that runs on each unsigned byte (0–255) and counts nonzero results. The predicate always wraps. Both reductions fit signed 32 bits even at maximum width.

The resulting integer passes through 0–32 stages with the same explicit arithmetic contract as v3. Filters alone are allowed. The browser API returns a pair of `BigInt` values for each survivor, preserving the original zero-based segment index even across rejected segments. More than 1,048,576 surviving pairs fails the invocation.

## Fixed segments and packets in v2

A `give.segments.v2` document adds exactly two required fields to v1, `slice` and `predicateArithmetic`. Both must be present even when null. The width remains in the range 1–1,048,576.

| Contract | Input framing |
| --- | --- |
| `Give.Segments.Fixed.v1` | Every segment consumes exactly `width` payload bytes. |
| `Give.Segments.Packets.v1` | Each packet starts with a four-byte unsigned little-endian length, followed by exactly that many payload bytes. Lengths from zero through `width` are valid. |

A null `slice` selects the entire payload. For a slice object, `offset` and `length` are nonnegative integers measured in bytes from the start of the payload. Their sum must fit within `width` at preflight and within each demanded payload at execution. A zero-length slice at the end is valid. A short header, incomplete payload or out-of-bounds slice fails before any reduction of that segment.

This example skips the first byte of each packet and adds the next two. The bytes `03 00 00 00 99 01 ff 04 00 00 00 aa 02 03 bb ff` produce `[["0","256"],["1","5"]]`. After two outputs the final `ff` is never inspected as a header. With `take: null` it would be a truncated header.

```json
{
  "schema": "give.segments.v2",
  "contract": "Give.Segments.Packets.v1",
  "ownership": "borrowed-call",
  "tail": "reject-demanded",
  "width": 4,
  "slice": { "offset": 1, "length": 2 },
  "reduction": "sumBytes",
  "predicate": null,
  "predicateArithmetic": null,
  "stages": [],
  "take": 2,
  "output": "indexed"
}
```

- `sumBytes` adds the selected unsigned bytes. `lengths` returns the selected byte count. Both require null `predicate` and null `predicateArithmetic`.
- `countWhere` requires a closed predicate and an explicit `predicateArithmetic` of `checked-i32` or `wrap-i32`. Only selected bytes invoke the predicate. Empty selections reduce to zero.
- As in segment v1, post-reduction stages run in order, subject to filtering. Each output retains the original segment or packet ordinal, including gaps left by rejected items.

## Stage order, stopping and arithmetic

A map replaces the current integer. A nonzero filter retains the current integer. A zero filter skips the remaining stages for that item. Repeated stages are valid. For v2, v3 and segments, `take` is required and is either null for unlimited output or an integer from 0 through 2147483647. It counts survivors globally after the final stage. Zero validates the full plan and returns zero-filled bins or an empty pair list without invoking any decoder or graph. After the last requested survivor the runner returns immediately. The CLI still loads the file into memory and line framing can look ahead.

Both evaluators check signed guards in order, then successful or skipped prerequisites, then demanded operands. Only the chosen selection arm runs. Checked stages fail on signed 32-bit overflow in addition, subtraction, multiplication or minimum int divided by −1. Wrapping stages keep the low 32 bits. Division truncates toward zero. Minimum int modulo −1 is zero in either mode. A zero divisor fails.

## Execution boundary and limits

JavaScript validates the document and manages framing, packet headers, slicing, decoding, stage order, filtering, stopping, reduction and output in both modes. In Wasm mode each validated graph, including a byte predicate, gets an import-free module exporting `run(i32) -> i32`. The emitter in `pipeline.js` compiles guards, `after` prerequisites, lazy selections and arithmetic. Checked operations widen to signed i64 and trap if narrowing changes the result. Memo and overflow flags reset on entry, even after a trap. Compilation requires Wasm support and permission to compile modules. There is no automatic fallback.

The wire limit is 3 MiB, the range limit is 8 KiB and each closed `monad.map.v1` body is limited to 1 MiB and 256 slots. Unknown fields, duplicate keys, fractional or exponential numbers, invalid UTF-8 and noncanonical contracts fail preflight. Unreachable slots are validated too. Input must remain stable during execution. This serial, in-memory host does not provide arbitrary callback binding, streaming I/O or cancellation.

## Build byte buffers

The scalar reader can share immutable pages during `ConcatBytes` and
`ReplaceByte`. A slice can cross pages. Host inputs remain snapshots and
the reader always returns ordinary `Uint8Array` values, including in a
record. The [construction checks](byte-pages.cjs) count typed array storage
separately from JS objects. Run them from the checkout after a Release build
of `Experiments/Library`. Supply a fresh output directory.

```sh
work=$(mktemp -d)
node Experiments/PipelineJS/byte-pages.cjs "$work/plans"
```

## Verify

Run `sh Experiments/PipelineJS/check.sh` with the .NET 10 SDK and Node. The compiler generates a temporary LogScan plan. The suite runs both backends against it, the [shared byte vectors](../RecordBcl/vectors.json) and hand-authored plans. Checks include skipped faults, graph sharing, mixed arithmetic, partial division, reuse after overflow, an exact sum beyond the safe JavaScript integer range, demanded tails, original indices, unsigned packet lengths, empty payloads, slice bounds, output limits, malformed documents and CLI behavior. A separate test counts header reads and calls to real Wasm exports across filtering and early termination.

With an existing LogScan document, run `node Experiments/PipelineJS/check.cjs PLAN VECTORS` and repeat with `--wasm` appended. The checks create a scratch directory beside the plan.
