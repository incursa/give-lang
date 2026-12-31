# Inline scalar columns

[scalar.js](scalar.js) reads `give.scalar.v17` with `monad.computation.v6` when at least one column operation occurs in the main plan or any step, including guarded code. Higher versions apply to [text ranges](Scalar.md#text-and-lines) and [record array lengths](#record-array-lengths). An ordinary `Bytes` literal containing an empty array still uses the existing literal rules. The reader checks the exact pair of labels and every signature before execution. Both proof settings retain dynamic checks for these plans.

No additional scripts are required for column operations. Use the [scalar API](Scalar.md) in Node or a browser with standard UTF-8 codecs, including `TextEncoder.encodeInto`. Read the original plan bytes with `GiveScalar.read(planBytes)`. Calls use the same scalar representations as other Give plans.

| Pure apply operation | Inputs | Output |
| --- | --- | --- |
| `ColumnCount.P` | bytes | int |
| `ColumnGet.P` | bytes, int | P |
| `ColumnAppend.P` | bytes, P | bytes |
| `ColumnSet.P` | bytes, int, P | bytes |

Replace `P` with exactly one of `sbyte`, `byte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`, `bool`, `bit`, `char`, `text`, `bytes` or `lines`. Each column is one [GIVECOL1 Array window](../Computation/Frozen/Collections/README.md) starting at byte zero. The 44-byte header includes the array type digest and little-endian count. The reader pins the fourteen type digests to keep execution synchronous. The checks derive each from its scalar port and the format's SHA-256 domains.

Operands follow normal guard, ordering and recovery rules. A demanded operation validates the complete window, including later cells on a read of the first one. Malformed encodings, mismatched headers and oversized writes produce InvalidValue (5). An invalid zero-based index on a valid column produces Bounds (3). UTF-8 is strict and preserves a leading BOM, embedded NUL, line breaks and normalization form. The maximum window is 1 MiB including its header, with at most 1,048,576 cells. The existing caller and literal limits still apply before execution.

Append and Set allocate a replacement. Reading bytes or lines returns detached values. A view must pass through `Retain` to become owned bytes. External frozen tables have their own loader and limits. Each invocation checks its input anew, so repeated growth can require quadratic work.

## Record array lengths

An array of records can carry its length independently of the columns that
store its fields. Counting rows can therefore check an update without
reading an unused field. A construction requirement can still fail.
`RecordReady` belongs to the retained entry model and is invalid in a scalar plan.

The following pure operations each take two `int` operands and return an
`int`. They are model operations. Give source can still define helpers
with these names.

* `CountAppend(length, limit)` returns `length + 1` when
  `0 <= length < limit <= 1048532`. Otherwise it raises `InvalidValue` (5).
  The maximum leaves room for the 44-byte header in a 1 MiB window.
  Wider cells can require a smaller limit.
* `CountReplace(length, index)` requires `0 <= length <= 1048532` or raises
  `InvalidValue` (5). It returns the unchanged length for
  `0 <= index < length` and raises `Bounds` (3) for other indices.

Guards and ordering predecessors run first. Both operations demand operands
left to right before checking the length. They do not scan column storage
or charge column bytes. A retained operation selects `give.scalar.v19`
with `monad.computation.v8`, including in private steps and dormant arms.

After Release builds of `Experiments/Library` and `Experiments/RequestHost`,
run `node Experiments/PipelineJS/array-lengths.cjs NEW_DIRECTORY` from the
repository root to compare checked and guided .NET with both JS proof modes.

## Metering

An optional synchronous host callback can enforce a cumulative byte budget.

```js
let remaining = 8 << 20;
const run = GiveScalar.read(planBytes, {
    chargeColumnBytes(n) {
        if (n > remaining) throw new RangeError("Column budget exhausted");
        remaining -= n;
    }
});
```

The closure above shares its budget across calls. Charges cover the bounded input before scanning, the payload length for a successful variable-width Get, and the complete output for a write. Writes also charge incoming byte payloads or two bytes per UTF-16 unit plus four per line. Fixed-width values carry no additional cell charge. Zero charges are omitted. Host exceptions propagate through recovery. These are logical byte counts, separate from heap use and iteration quotas.

## Verification

Run `node Experiments/PipelineJS/columns-check.cjs` from the checkout root. Supply an optional new HTML file path to generate a standalone browser check of all fourteen domains in both proof modes. The page embeds the same scalar interpreter and independent test vectors.
