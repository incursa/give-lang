# Give projects and record pipelines

The checkout-local `give` launcher requires a POSIX shell and the .NET 10 SDK. It rebuilds the relevant tools incrementally and sends build output to stderr. Use a fresh directory for each build.

```sh
mkdir -p tmp
printf '2\n-1\n8\n' > tmp/numbers
./give check examples/records/Total.gv.json
./give plan examples/records/Total.gv.json > tmp/total.json
./give run examples/records/Total.gv tmp/numbers
./give run-plan tmp/total.json - 2 < tmp/numbers
node Experiments/PipelineJS/run.cjs tmp/total.json tmp/numbers
node Experiments/PipelineJS/run.cjs --wasm tmp/total.json tmp/numbers
./give compile --target cil examples/records/Total.gv.json tmp/TotalLibrary
```

Each run prints `["20"]`. Decimal strings keep 64-bit bins exact in JSON. The two Give run commands use the plan interpreter. The build command separately emits a library with a synchronous `Run` export accepting stable bytes, a RecordSource, RangeOptions and a cancellation token. See [LogScan](../../Benchmarks/LogScan/) for a host that uses this export. The [JavaScript reader](../PipelineJS/) operates directly on the plan bytes.

## Source and binding

A [v3 project](../../examples/unified/) names only its source. Binding precedes plan selection. See that guide for the scalar input and output conventions. Total, Telemetry and Packets use v3. The integration suite recompiles each through v2 and checks for the same plan bytes. The instructions below describe older [project](../../Compiler/GiveProject.cs) profiles and the streaming plans shared with v3.

```json
{"schema":"give.project.v2","profile":"records","source":"Total.gv"}
```

Use one sibling UTF-8 source and a manifest ending in `.gv.json`. Passing `Total.gv` directly loads `Total.gv.json` and checks that its source field names exactly `Total.gv`. The earlier `.give` and `.give.json` forms still work. Limits are 1 MiB and 16 KiB respectively. Links on the files, paths in the source field, unknown fields and duplicate keys fail. An optional UTF-8 BOM is accepted. The v2 project schema supports records and segments. Use v1 for integer, text or data profiles with the check command. Source diagnostics use the source filename and one-based line and UTF-16 column. The other launcher commands target the records and segments profiles. The older multi-source library manifest remains separate.

[Total.gv](../../examples/records/Total.gv) binds a sequence of logical collections. The compiler needs no application-specific recipe.

```text
long main(lines input)
{
    var values = Decode(input, Numbers.Int32);
    var accepted = Filter(values, Positive);
    var totals = Map(accepted, Double);
    return Sum(totals);
}
```

The [records binder](../../Compiler/RecordProgram.cs) admits one Decode, up to 32 Filter and Map stages in any order, an optional Take and a final Sum or Histogram. Each step consumes the previous collection. A v2 pipeline without Map inserts an identity map and has room for up to 31 filters. V1 requires a Map. The two supported decoders are [Numbers.Int32 and Http.Status](../RecordBcl/). A nonzero predicate admits the record. Filter and Map name closed unary integer helpers. Helpers use existing library binding and diagnostics, including checks on unused code. The operation names and both decoder namespaces are reserved for this profile's entry bindings and top-level functions. A closed integer expression supplies a histogram width of 1 through 65,536. Use `counts main(lines input)` for histograms. The two entry result types are specific to this profile.

The [jq example](../../Benchmarks/Jq/Case.gv) filters, maps, filters again and maps again. To limit the result, replace `return Sum(scores);` with the following two lines.

```text
var first = Take(scores, 10);
return Sum(first);
```

The nonnegative integer count limits the number of **surviving** values in input order across the entire stream. A nonzero filter preserves its input. Each map replaces it. No later stage sees a rejected item. Zero demand checks the plan and bindings but never invokes the decoder. After the limit is reached, a malformed suffix does not fail the result. Physical reads may run ahead. Stable-byte hosts may also index boundaries in advance.

The same [pipeline document](../Computation/PipelinePlan.cs) can be constructed without source. The host chooses the physical schedule. Generated CIL rejects After and accepts straight-line rules up to the 256-slot model limit. Rules with guards or selections are limited to 32 slots and 64 expanded occurrences. CIL generation for legacy v1 and v2 record plans excludes Div and Mod. Explicit v3 arithmetic and segment rules support these operations. A valid interpreter plan outside that subset fails at build time. The language and model stay independent of this backend limit.

## Expressions and bounds

With `give.project.v2`, collection operations compose in the first argument. A named intermediate or alias, including the final result, has the same meaning as the nested form. Each pipeline is linear. The integer operands of Take, Histogram, Segments, Packets and Slice accept closed expressions including locals, grouped arithmetic and pure integer helpers. They cannot depend on input bytes. Binding checks unused names and types. Demand determines whether arithmetic executes. A serial predecessor is still required. The limit is 64 scalar bindings and size operands together, with the ordinary library expansion bounds.

For example, these forms of the same query select two values. The decoder and helper parameters refer to operations. They cannot be replaced with arbitrary integer values.

```text
long main(lines input)
{
    var n = Twice(1);
    return Sum(Widen(Take(Decode(input, Numbers.Int32), n)));
}

int Twice(int n) { return n * 2; }
```

Replace the body with `return Sum(Take(Decode(input, Numbers.Int32), 2));` to obtain the same plan. `Widen` explicitly requests the lossless signed conversion done by Sum or Indexed and is permitted only immediately before those terminals. It does not change earlier Int32 operations or allow long-valued helpers.

## Integer arithmetic

In v2 projects, Map, Filter and CountWhere check signed Int32 intermediates throughout the helper, including nested calls. Request modular arithmetic with WrappingMap, WrappingFilter or WrappingCountWhere for that operation only. CheckedMap and CheckedFilter remain valid. V1 projects retain their wrapping defaults. Plan bounds are checked in v2 regardless of stage options. Add, subtract, multiply and the minimum signed integer divided by −1 can overflow. Remainder in the last case is zero. Division and remainder by zero fail in either mode. A failing operation in an undemanded arm stays dormant. Sums and histogram counters use checked Int64. This feature does not promote an entire expression to 64 bits.

For example, replacing `Map(kept, Shift)` in [Case.gv](../../Benchmarks/Jq/Case.gv) with `CheckedMap(kept, Shift)` makes input 1073741824 fail at multiplication. The original wraps and produces 2147483635. A v2 records project or a checked stage in v1 selects `monad.pipeline.v3`, with an explicit `arithmetic` field of `wrap-i32` or `checked-i32` on each stage. Existing v1 and v2 plans retain their behavior.

## Fixed-width byte segments

Select v3 with a source-only sibling `.gv.json`, or the older v2 manifest with `"profile":"segments"`. Try the [telemetry sample](../../examples/segments/Telemetry.gv) with three packets and one extra byte.

```sh
printf '\001\002\003\004\000\000\000\000\007\006\000\000x' | ./give run examples/segments/Telemetry.gv -
```

Expect `[["0","10"],["2","13"]]`. Each accepted output pairs its zero-based source ordinal with its final value, both decimal strings. The two requested matches complete before the trailing byte. An incomplete **demanded** segment fails. The stream provider reads only the bytes requested for each current segment. JS loads all input before evaluation.

An `indexed main(bytes input)` starts with `Segments(input, width)` for a width from 1 to 1,048,576. The resulting collection may flow into `SumBytes` or `CountWhere`. The former sums unsigned bytes. The latter counts nonzero results of a unary Int32 helper applied to individual bytes. At maximum width either total fits a signed 32-bit integer. Up to 32 ordinary or checked map and filter stages may then transform each total. An optional terminal Take counts surviving segments. Return `Indexed(items)` to publish at most 1,048,576 pairs. This is a restricted collection type. Slices cannot escape, be stored or be passed to arbitrary callbacks in Give source.

[SegmentPlan](../Computation/SegmentPlan.cs) specifies `give.segments.v1`, the `Give.Segments.Fixed.v1` provider, `borrowed-call` ownership and `reject-demanded` tail policy. The plan carries no machine-specific worker choices. The [provider](../RecordBcl/Segments.cs) owns framing, the [runtime](../Runtime/SegmentExecution.cs) owns the synchronous per-slice reduction and output cap, and the host owns input and serialization. The execution path is sequential regardless of the requested worker ceiling. A custom provider must obey the contract, including synchronous invocation, stable bytes, cancellation and immediate stopping. A matching name cannot establish those properties.

`./give compile --target cil` emits SegmentPipeline.dll and Monad.Runtime.dll. [SegmentHost](../../Benchmarks/Discovery/SegmentHost/) shows how to bind the provider and call the generated method. See the [portable JS and Wasm reader](../PipelineJS/) for the independent execution path.

## Variable payloads and publication

V2 segment plans use `give.segments.v2`. They preserve the framing contract and explicitly describe any slice and byte predicate arithmetic. `Packets(input, maximum)` uses [four-byte unsigned little-endian lengths](../SegmentBclChecks/) and permits empty payloads. The maximum is 1 through 1,048,576. Use `Slice(items, offset, length)` once before reduction on either framing. Slice offsets refer to payload bytes. A range exceeding the maximum fails binding. A range exceeding an actual demanded payload fails execution. `Lengths(items)` returns the selected byte count.

Try [Packets.gv](../../examples/segments/Packets.gv) with two complete packets and a stray byte that is never demanded.

```sh
printf '\003\000\000\000a\004\005\004\000\000\000b\002\005xX' | ./give stream examples/segments/Packets.gv -
```

This prints `["0","9"]` and `["1","7"]` on separate lines. `give run` buffers the result and prints a single JSON array only on success. `give stream` writes each pair immediately. On failure, check the nonzero exit status and treat earlier lines as a prefix. No retry, rollback or exactly-once external delivery is provided. Both modes retain the pair cap.

The emitted segment DLL also exports `int Visit(SegmentSource source, CancellationToken token, Action<long,long> publish)`. The callback sees an ordinal and a value, never the borrowed bytes. Successful return acknowledges a pair. A throwing callback stops demand and its own side effects may already be visible. Cancellation at a successful callback boundary keeps that receipt and prevents another. Bind the exact fixed or packet provider specified by the plan.

## Bounds and ordering

The CLI binds the exact LF range and decoder names before opening input. Only those stateless decoders permit this framing. Arbitrary ranges, ordered callbacks, mutable captures and custom folds have no implied partition permission.

[LineReduction](../Runtime/LineReduction.cs) reads a forward-only stream without Take in waves of up to the requested worker count. Each block contains complete records. LF counts toward a 1 MiB line limit. A final line can omit LF. The stream is borrowed, may be read ahead, and stays open on failure. The CLI owns its input handle. Cancellation is cooperative between synchronous reads and callbacks. A blocked read needs to return before cancellation can finish.

With Take the stream is scanned sequentially, even when multiple workers are requested. One record buffer and up to 16 KiB of read-ahead allow an early stop on nonseekable input. The 4 GiB limit applies to consumed bytes.

For full reductions at width W the runtime holds up to W blocks plus one scratch block, W private vectors and a final vector. This bounds logical payload, excluding the stream's own buffering, host allocations, GC and process memory. Workers default to the smaller of four and the logical processor count. Requests from 1 to 64 include the caller. The existing worker budget may admit fewer helpers. Small inputs fit one block.

Each record contributes at most one signed 32-bit value or one count. Every record consumes at least one byte. With a 4 GiB input cap each possible partial sum is between −2⁶³ and 2⁶³−2³². This justifies checked 64-bit addition in any partition, including negative terms. Empty inputs yield zero vectors. For full reductions the runner drains a wave, folds results in input order and publishes only after EOF. Earlier callback errors win over later ordinary failures and I/O lookahead failures. Caller cancellation can discard a wave before folding. A successful diagnostic trace of the stable LogScan path does not describe the streaming schedule.

## Tests

Run `sh Experiments/Architecture/check.sh`. [Independent compiler controls](../RecordChecks/adversary.py) exercise diagnostics and malformed projects. [Differential checks](../RecordChecks/check.py) compare the interpreter, CIL, JavaScript and WebAssembly stages against Python expectations, including a Python-authored graph. [Line checks](../LineChecks/) control worker overlap, error ordering and cancellation. [BCL vectors](../RecordBcl/vectors.json) cover byte-level behavior across hosts.
