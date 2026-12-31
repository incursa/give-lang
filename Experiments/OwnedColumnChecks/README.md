# Owned scalar columns

`Monad.Computation.Frozen.OwnedColumn` operates on one **GIVECOL1 Array**
window. The 44-byte header carries the existing magic, scalar array digest
and little-endian count. Cells follow the [frozen collection encoding](../Computation/Frozen/Collections/README.md).
There is no table frame, provider, runtime registration or proof of a domain
predicate. The digest identifies a layout. It does not approve the data.

```csharp
var empty = OwnedColumn.Empty("int");
var one = OwnedColumn.Append("int", empty, 12);
var two = OwnedColumn.Set("int", one, 0, 19);
int original = (int)OwnedColumn.Get("int", one, 0); // 12
int length = OwnedColumn.Count("int", two);        // 1
```

Use exactly the CLR scalar representations accepted by the frozen codec,
including `Bit`, `Rune`, `byte[]` and `string[]`. Each operation validates
the header, count, schema, all cells and exact end before checking the index.
Previous successful calls confer no trust. Invalid data throws `InvalidDataException`. An index
outside a valid column throws `ArgumentOutOfRangeException` before Set
examines the incoming element. Invocation order, lazy demand and recovery
belong to the caller. No array is retained across calls.

## Resource policy

An inline window occupies at most 1,048,576 bytes **including the header**,
with at most 1,048,576 items. Thus even one-byte cells fit at most 1,048,532
items. A lines cell contains at most 65,536 strings. Larger deployments must
use the existing external collection path.

The optional callback charges logical data work. A refusal or cancellation
escapes unchanged. Only positive amounts are passed to the callback.

- Unknown ports and impossible input array extents need no data scan. A
  bounded window costs its entire byte length before validation. This
  includes integer columns, malformed windows and out-of-range lookups.
- Count and fixed-width reads have no further charge. A variable-width Get
  charges the selected payload bytes excluding the outer length prefix
  before decoding. A lines payload includes each line's four-byte length.
- Append and Set check known minimum extents before walking a variable
  input. Bytes cost their length. Text costs two bytes per UTF-16 unit
  before strict UTF-8 sizing, even on failed encoding. Lines charge four
  bytes per item before copying references, then the text cost of each
  visited string. Impossible lengths can fail before reading the contents.
- A successful write charges the entire resulting window before allocating
  it. The callback is the sole logical data meter here. Do not also debit
  the same work via generic operation inspection or result charging.

## Work and ownership

For signed and unsigned 8-, 16-, 32- and 64-bit integers, every word is a
valid value. The codec snapshots the 44-byte header, checks its magic and
array type, checks the count limit, and requires exactly
`44 + count * width` bytes using checked arithmetic. This validates the
entire integer window without visiting other cells. Count needs only the
header and length. Get also copies one selected word (up to eight bytes)
before decoding. Both use constant work and space with respect to row count,
apart from any caller-supplied callback. Shape and digest construction still
use fixed-size temporary storage.

Append and Set reconstruct the header and copy the retained payload into a
new result. Without a callback, an integer write needs no input-sized
temporary array. With a callback, it snapshots the input before the output
debit, so a callback that changes the original bytes cannot change the
accepted payload. Changes during the first debit are visible to validation.
This also applies when a runner supplies the callback for cancellation alone.
The API provides no atomic snapshot across concurrent writers.

Boolean, bit, Unicode scalar, bytes, text and lines columns still take a
full input snapshot and validate each cell, including unselected suffixes.
Lines validation can allocate bounded payload copies. Get detaches mutable
results. Writes also snapshot mutable incoming values. Each successful
write produces a new window, so building a column one append at a time
still has quadratic total copying and logical charges. The meter counts
logical data work independently of managed allocations. Cancellation is
cooperative at debit boundaries.

## Reproduce

Run the following commands from the source root with .NET 10.

```sh
for suite in OwnedColumnChecks ColumnRunnerChecks FrozenCollectionChecks; do
    dotnet build "Experiments/$suite" -c Release -m:2 -nr:false
    dotnet "Experiments/$suite/bin/Release/net10.0/$suite.dll"
done
```

OwnedColumnChecks covers independent hashes and wire vectors for all 14
ports, parity with frozen windows, malformed lengths, first, middle and
last selections at maximum aligned sizes, debit refusal, callback mutation
and failure precedence. [ColumnRunnerChecks](../ColumnRunnerChecks/README.md)
covers checked and prepared dispatch, dormant branches, recovery, iteration
and exact budgets. A malformed window still yields InvalidValue (5) before
an invalid index can yield Bounds (3). FrozenCollectionChecks exercises
the separate external table path. These are bounded examples and make no
claim about dictionary key equality or deployment performance.
