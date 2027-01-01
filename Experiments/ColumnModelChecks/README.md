# Checked column model

Run the source-independent checks from the repository root with .NET 10.

```sh
dotnet build Experiments/ColumnModelChecks -c Release -m:2 -nr:false --artifacts-path tmp/model -p:NuGetAudit=false
dotnet tmp/model/bin/ColumnModelChecks/release/ColumnModelChecks.dll
```

A checked application uses an exact, case-sensitive name ending in a dot and one owned scalar port. For a port P, the operation signatures are

| Name | Inputs | Result |
| --- | --- | --- |
| ColumnCount.P | bytes | int |
| ColumnGet.P | bytes, int | P |
| ColumnAppend.P | bytes, P | bytes |
| ColumnSet.P | bytes, int, P | bytes |

Every retained operation matters, including a dormant branch or an uninvoked linked part. In the absence of a newer operation, a column use selects `give.computation.v6`, `give.scalar.v17`, `give.composition.v11` and `give.entries.v15` at the corresponding boundaries. Each reader rederives its own version. A byte literal alone carries no column meaning. Ordinary literal budgets still apply. Column-containing bodies keep dynamic checks. Payload shape, indexing, failure handling and evaluation belong to the runtime.

For a legacy producer that defines its own activity names, explicitly use `PlanDocument.ReadGeneric` and `WriteGeneric` for v1 through v5. This includes unary map capabilities. An exact signature collision stays opaque on this path. Checked scalar and entry validation reject implicit reinterpretation of those plans. Never retry a rejected checked document through the generic reader. An exact pure column application requires at least v6 on the ordinary plan reader. Qualified host, scalar and user calls keep their existing meaning.

The 48 fixtures in [LegacyDocuments.cs](LegacyDocuments.cs) cover the pre-column
computation, scalar, composition and entry versions, including the three wide
variants. Each reader must reproduce its input exactly. Only the computation
fixtures also pass through the generic reader. To reproduce the aggregate
SHA-256, join the emitted Give JSON documents in fixture order, normalize
line endings to LF and append LF after every document. Individual hashes
cover capability collisions and opaque data. Readers reject a different
schema prefix even when the version number matches. The project references
only the computation model.

## Record array lengths

An index can be checked without reading the data column that happens to
come first. The compiler carries a checked length and any nested construction
requirements alongside the columns. [Readings](../../examples/learn/Readings.gv)
demonstrates a valid count with an unused division by zero.

| Pure operation | Result on success | Failure |
| --- | --- | --- |
| `CountAppend(int size, int limit)` | `size + 1` for `0 <= size < limit <= 1048532` | `InvalidValue` otherwise |
| `CountReplace(int size, int index)` | `size` when `0 <= index < size` | `InvalidValue` for size outside 0 through 1,048,532, then `Bounds` for an invalid index |
| `RecordReady(record value)` | 1 after the enclosing construction and its validators succeed | The first required construction failure |

The maximum count is 1 MiB minus the 44-byte header for one-byte cells.
Use the smallest capacity across the row’s fields. A variable-width cell
needs at least four bytes. The full encoded payload must still fit whenever
its column is demanded. `RecordReady` belongs only to retained entries.
It observes the constructor without requiring unrelated fields. Scalar
lowering preserves the prerequisites directly. Explicit serial work,
index expressions and the original update chain stay visible.

| Highest operation family | Computation | Scalar | Composition | Entry | Listing |
| --- | --- | --- | --- | --- | --- |
| Column | v6 | v17 | v11 | v15 | `checked.columns.1` |
| Unicode scalar range | v7 | v18 | v12 | v16 | `checked.ranges.1` |
| Length or construction | v8 | v19 | v13 | v17 | `checked.lengths.1` |

Version selection includes dormant operations, loop steps and linked
definitions. A qualified user function with a similar name stays a call.
See the [portable listing](../ModelLanguage/examples/Lengths.gasm),
[model tests](../ExpressionChecks/ArrayLengthModelChecks.cs) and
[source tests](../ExpressionChecks/ArrayLengthChecks.cs) for exact
signatures, replay of old pins and competing faults. The independent
[JavaScript](../PipelineJS/array-lengths.cjs) and
[Wasm](../NumericWasmChecks/array-lengths.cjs) checks exercise the two
integer operations without changing the target calling convention.
