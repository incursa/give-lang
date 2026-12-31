# One Give project, separate execution limits

Use a sibling manifest such as [Bill.gv.json](Bill.gv.json).

```json
{"schema":"give.project.v3","source":"Bill.gv"}
```

There is no profile or target field. From the checkout root with .NET 10, try these commands.

```sh
./give check examples/unified/Bill.gv
printf '12' | ./give run examples/unified/Bill.gv -
printf '12' | ./give run examples/unified/Label.gv -
printf '%s' '-4' | ./give run examples/unified/Projection.gv -
printf '1234' | ./give run examples/unified/Bytes.gv -
printf '%s\n' -3 3 8 junk | ./give run examples/unified/Readings.gv -
printf '12345678' | ./give run examples/unified/Frames.gv -
```

| Program | Expected JSON | What to look for |
| --- | --- | --- |
| [Bill](Bill.gv) | `"3000"` | The condition chooses a rate. The argument widens before multiplication. |
| [Label](Label.gv) | `"3000"` | The same cost function accepts a number parsed from text. Narrow checks the result before formatting. |
| [Projection](Projection.gv) | `"-4"` | Reading implements Measured. Only the amount is needed. Making main serial would demand the failing sibling. |
| [Bytes](Bytes.gv) | `"MTIz"` | The first three bytes are returned as base64. Retain copies a borrowed subrange. |
| [Readings](Readings.gv) | `["13"]` | FirstTwo receives and returns an integer collection. The final malformed record is outside the demanded prefix. |
| [Frames](Frames.gv) | `[["0","101"],["1","109"]]` | Two four-byte segments retain their ordinals. The selected ASCII bytes sum to 50 + 51 and 54 + 55. |

## Check, plan, run

`give check` calls [BindGive](../../Compiler/DataCompiler.Give.cs). Every declaration and both arms of a choice must type-check, even if they will never run. Calls use ordinary typed parameters. Only explicit stage functions, step functions and decoders occupy capability positions. Helpers are finite and acyclic. There are no ambient resource reads in these projects.

`give plan` additionally checks representation limits. For example, `long main(int a,int b){return Widen(a)+b;}` checks but reports GV3000 when planned because the runner accepts at most one input. A type error in either helper is diagnosed before this limit. The graph has at most 256 slots after expansion. A call chain can include 128 nested calls. Value choices share the 64-part expression budget and nest up to 16 deep. Each arm in `if (test) { value } else { value }` contains one expression. Statement blocks use the earlier terminal form with a return in each arm.

```sh
mkdir -p tmp
./give plan examples/unified/Bill.gv > tmp/bill.json
printf '12' | ./give run-plan tmp/bill.json -
node -e 'require("./Experiments/PipelineJS/scalar.js"); console.log(GiveScalar.read(require("fs").readFileSync("tmp/bill.json"))(12n))'
```

| Plan | Execution |
| --- | --- |
| [give.scalar.v1 and v2](../../Experiments/Computation/ScalarPlan.cs) | [Checked .NET interpreter](../../Experiments/MapExecution/ScalarRunner.cs). The [independent JS reader](../../Experiments/PipelineJS/Scalar.md) accepts integer and byte graphs including bounded folds. See [checked examples and limits](../give/). [Direct CIL and Wasm](../../Experiments/NumericHost/) cover the checked numeric subset. |
| [Record pipelines](../../Experiments/Computation/PipelinePlan.cs) and [segment plans](../../Experiments/Computation/SegmentPlan.cs) | Existing .NET runner, JS, optional Wasm stages and CIL build within the [documented emitter subset](../../Experiments/RecordRunner/). No automatic fallback to another arithmetic mode. |

The [runner](../../Experiments/RecordRunner/Program.cs) accepts a file or stdin. A scalar entry with no parameter ignores the input. Scalar inputs are limited to 1 MiB. Input is strict UTF-8 for text, split text for materialized lines, raw bytes for bytes and signed decimal for integers. Scalar JSON uses decimal strings for integers, base64 for bytes, strings for text and arrays for lines. Existing streaming plans keep their reduction vector or indexed-pair JSON format, including a one-element vector for Sum. Record framing uses the LF decoder contract.

## Type and lifetime rules

- A literal uses the smallest signed type that fits, either `int` or `long`. Arithmetic checks the width of each demanded operation. In `long main(int n){return n*2;}` multiplication can overflow before the return widens it. Use `Widen(n)*2` to multiply in 64 bits. `Narrow(x)` fails outside the int range. Mixed arithmetic and numeric choice arms widen int to long. Signed less-than compares directly. Numeric conditions test for nonzero.
- Flat records have 1–64 fields of type int, long, text, bytes or lines. Helpers may construct, pass, select and return them. Access a field on a variable, a call or a grouped expression. A shape requires matching field names and exact types. An interface additionally requires an explicit implementation. Neither asserts behavioral laws. Concrete records retain their declared identity. Projected fields are independent unless a serial dependency requires the whole producer. The process boundary currently accepts built-in types only.
- Scalar `bytes` values are immutable snapshots. `Byte(n)` checks 0–255. `ByteAt(data,index)` returns an int. `Slice(data,offset,length)` borrows a `view` for the invocation. Indexing, slicing and `ByteCount` also accept views. Ranges are relative to their parent. `Retain(view)` produces independent bytes. A view cannot be stored in a record or passed across main. Streaming `slices` describe ordered payloads with a narrower per-callback lifetime.
- Helpers can use `lines`, `bytes`, `ints`, `longs`, `slices`, `counts` and `indexed` in signatures. Streaming plans require one unguarded path from the input through a decoder or framing operation. Bounds are closed integer graphs. Map, Filter and CountWhere require named unary int functions. Their current plans admit int-only graphs. WrappingMap, WrappingFilter and WrappingCountWhere explicitly select modular arithmetic. Take is global and terminal apart from widening and reduction. Widen maps ints to longs before Sum or Indexed. Borrowed frames allow one subrange. Fan-out, nested streams, general loops and arbitrary captures are outside these plans.

Run `sh Experiments/Architecture/check.sh` to include the [value matrix](../../Experiments/LanguageChecks/ValueMatrix.cs), [CLI and cross-engine tests](../../Experiments/LanguageChecks/unified.py), lifetime checks and compatibility suites.
