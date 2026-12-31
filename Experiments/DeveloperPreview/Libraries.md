# Choosing a Give library

Use a [series or set](#collections) to keep every reading or count distinct bins. Use a [dictionary](#keys-and-values) to look up a cut by bin. You can also jump to [numbers, text and bytes](#numbers-text-and-bytes) or [HTTP and C#](#http-and-c).

## Test a real caller

Run this from the development checkout root with the .NET 10 SDK and a POSIX shell. The multi-file test command needs the current checkout or matching development tools.

```sh
c=examples/collections
b="$c/inventory/bins"
f="$b/typed/frozen"
./give test --package --entry Desk.main \
  --source "$f/Stock.gv" --source "$f/Locations.gv" \
  --source "$c/FrozenDictionary.gv" --source "$c/inventory/Length.gv" "$b/Desk.gv"
```

Expect 11 cases to pass in both checked and prepared execution. [Desk.gv](../../examples/collections/inventory/bins/Desk.gv) is the entire caller.

```give
namespace Desk;

import Stock;

public int main(int number) {
    return Cut(number);
}
```

[Stock](../../examples/collections/inventory/bins/typed/frozen/Stock.gv) imports the other three libraries. Each `--source` supplies a file to the compiler. Only direct imports put public names in scope. Desk can call `Cut`. Stock’s private table and the types from its imports remain hidden. Keep each `.gv.json` project beside its source and the [saved predictions](../../examples/collections/inventory/bins/Desk.gv.tests.json) beside Desk.

| Bin | Expected result | Why |
| --- | --- | --- |
| 1 | 0 | The rack has a zero-inch cut. |
| 7 | 3302 | Thirteen inches at 254 tenths of a millimetre per inch. |
| 2 | 508 | A missing bin takes the two-inch fallback. |
| 0 | `Contract` | A bin identifier must be positive. |
| 12 | `Overflow` | The stored length fits an integer, but the conversion overflows. |

In a copy of [Inventory Lab](../Editor/Inventory.md), choose **Give: Bind Library Consumer** in VS Code with those five saved files, then **Give: Test Bound Cases** on Desk. Change `Inches(13)` to `Inches(14)` in Stock, save, rebind and test again. The second case catches the new value of 3556. Restore 13 before continuing.

To reuse the exact library versions, [pack and pin all four](../../examples/collections/inventory/bins/typed/frozen/README.md#run-the-same-two-callers). The second caller, Counter, returns position 2 for bin 12. Asking for a position never demands a length conversion.

## Collections

Updates return a new value. Keep it in a local or pass it on. Earlier values still represent the original collection. Try the [parcel desk](../../examples/collections/growth/README.md) with all three collections. Select a signature below to read the implementation.

| Import | Public operation | Example and behavior |
| --- | --- | --- |
| `Give.Stacks` | [`public Stack<T> Empty<T>()`](../../examples/collections/Stack.gv) | `Empty<Frame>()` creates an empty stack. |
| `Give.Stacks` | [`public Stack<T> Push<T>(Stack<T> stack, T value)`](../../examples/collections/Stack.gv) | `Push(frames, Frame(10, 2))` returns a new stack with this frame on top. |
| `Give.Stacks` | [`public T Peek<T>(Stack<T> stack)`](../../examples/collections/Stack.gv) | Read the top element. An empty stack gives `Bounds`. |
| `Give.Stacks` | [`public T PeekAt<T>(Stack<T> stack, int offset)`](../../examples/collections/Stack.gv) | Read down from the top. Zero is the top. A negative offset or one at or beyond the depth gives `Bounds`. |
| `Give.Stacks` | [`public T PeekOr<T>(Stack<T> stack, T fallback)`](../../examples/collections/Stack.gv) | Under ordinary demand, only an empty stack needs the fallback. |
| `Give.Stacks` | [`public Stack<T> ReplaceTop<T>(Stack<T> stack, T value)`](../../examples/collections/Stack.gv) | Replace the current frame at the same depth. An empty stack gives `Bounds` when the write is demanded. |
| `Give.Stacks` | [`public Stack<T> Pop<T>(Stack<T> stack)`](../../examples/collections/Stack.gv) | Drop the top element. An empty stack stays empty. |
| `Give.Stacks` | [`public int Depth<T>(Stack<T> stack)`](../../examples/collections/Stack.gv) | Return the number of elements still on the stack. |
| `Give.Stacks` | [`public Stack<T> TrimStack<T>(Stack<T> stack)`](../../examples/collections/Stack.gv) | Drop the positions above the current depth. |
| `Give.Sequences` | [`public List<T> NewList<T>()`](../../examples/collections/Sequences.gv) | Create an empty immutable list, for example `NewList<int>()`. |
| `Give.Sequences` | [`public List<T> FromArray<T>(T[] values)`](../../examples/collections/Sequences.gv) | Use an immutable array as a list without appending its elements again. |
| `Give.Sequences` | [`public T[] ToArray<T>(List<T> items)`](../../examples/collections/Sequences.gv) | Return the live positions for indexing, `foreach` or a typed array parameter. Hidden positions stay private. |
| `Give.Sequences` | [`public List<T> AddLast<T>(List<T> items, T value)`](../../examples/collections/Sequences.gv) | Add one value after the last item. Keep the returned list. |
| `Give.Sequences` | [`public List<T> AddRange<T>(List<T> items, List<T> more)`](../../examples/collections/Sequences.gv) | Append the second list in order. `AddRange(xs, xs)` repeats the original items once. |
| `Give.Sequences` | [`public int ListCount<T>(List<T> items)`](../../examples/collections/Sequences.gv) | Return the number of visible items. |
| `Give.Sequences` | [`public T ItemAt<T>(List<T> items, int index)`](../../examples/collections/Sequences.gv) | Read a zero-based position. Outside the list gives `Bounds`. |
| `Give.Sequences` | [`public T ItemOr<T>(List<T> items, int index, T fallback)`](../../examples/collections/Sequences.gv) | Request the fallback on a missing position under ordinary demand. |
| `Give.Sequences` | [`public List<T> SetItem<T>(List<T> items, int index, T value)`](../../examples/collections/Sequences.gv) | Replace an existing item. An out-of-range write gives `Bounds` when demanded. |
| `Give.Sequences` | [`public Buffer<T> NewBuffer<T>()`](../../examples/collections/Sequences.gv) | Start an empty batch with no previous storage. |
| `Give.Sequences` | [`public int Written<T>(Buffer<T> buffer)`](../../examples/collections/Sequences.gv) | Count values written since the last reset. |
| `Give.Sequences` | [`public Buffer<T> Write<T>(Buffer<T> buffer, T value)`](../../examples/collections/Sequences.gv) | Return the buffer with the next value written. |
| `Give.Sequences` | [`public Buffer<T> WriteRange<T>(Buffer<T> buffer, List<T> items)`](../../examples/collections/Sequences.gv) | Write the visible items in order, reusing vacant positions before growing the buffer. |
| `Give.Sequences` | [`public Buffer<T> Reset<T>(Buffer<T> buffer)`](../../examples/collections/Sequences.gv) | Return to position zero. Old cells can remain allocated. |
| `Give.Sequences` | [`public Buffer<T> TrimBuffer<T>(Buffer<T> buffer)`](../../examples/collections/Sequences.gv) | Keep only the written positions after a reset or partial rewrite. |
| `Give.Sequences` | [`public List<T> Snapshot<T>(Buffer<T> buffer)`](../../examples/collections/Sequences.gv) | Read the written prefix as an immutable list. |
| `Give.Sequences` | [`public Buffer<T> ToBuffer<T>(List<T> items)`](../../examples/collections/Sequences.gv) | Continue writing from a list while keeping the original list. |
| `Give.Sequences` | [`public List<T> TrimList<T>(List<T> items)`](../../examples/collections/Sequences.gv) | Copy only the live prefix when the list retains spare positions. |
| `Collections` | [`public Series<T> Push<T>(Series<T> xs, T value)`](../ArrayExamples/Series.gv) | `Push<int>(Start<int>(), 9)` creates a one-element series. |
| `Collections` | [`public T Read<T>(Series<T> xs, int n, T fallback)`](../ArrayExamples/Series.gv) | `Read<int>(xs, 0, -1)` returns the first item or `-1` if empty. Negative indices also take the fallback. |
| `Collections` | [`public Series<T> Change<T>(Series<T> xs, int n, T value)`](../ArrayExamples/Series.gv) | Replace an existing element. A bad index fails with `Bounds`. |
| `Give.Sets` | [`public Set<T> Insert<T>(Set<T> values, T item)`](../../examples/collections/sets/Set.gv) | `Insert(route, BinId(7))` keeps the original position if 7 is already present. |
| `Give.Sets` | [`public bool Contains<T>(Set<T> values, T item)`](../../examples/collections/sets/Set.gv) | Compare until the first match. An empty set needs no comparison. |

Try [adding a ninth cut](../../examples/collections/inventory/grow/README.md) or [counting distinct picks](../../examples/collections/sets/README.md). For a plain array use `Append`, `ReplaceAt`, `Count` and zero-based indexing. A direct read outside the array fails with `Bounds`. See [array rules](Language.md#grow-an-immutable-collection).

### Reuse a saved batch

Keep a list before resetting a buffer. You can write that list back into the
same buffer, even if a new item takes the first position.

```give
var batch = Write(Write(NewBuffer<int>(), 3), 5);
var saved = Snapshot(batch);
var next = WriteRange(Write(Reset(batch), 1), saved);
var values = ToArray(Snapshot(next));
```

`values` holds 1, 3 and 5. The list in `saved` still holds 3 and 5.
`ToArray` can reuse a full array. When a shorter prefix hides old positions,
it copies only the live items. The [token history](../CollectionContracts/Composition/TokenHistory.gv)
uses `ToArray` to pass an edited token list to the Give parser.

## Keys and values

A [typed dictionary](../../examples/collections/inventory/bins/typed/README.md) stores a `BinId` and an `Inches` value together. Supply [Dictionary.gv](../../examples/collections/Dictionary.gv) for these `Collections` operations. The series above uses the same namespace in a separate library.

| Public operation | What to expect |
| --- | --- |
| [`public Dictionary<K, V> Empty<K, V>()`](../../examples/collections/Dictionary.gv) | Start with `Empty<BinId, Inches>()`. |
| [`public Dictionary<K, V> Add<K, V>(Dictionary<K, V> d, K key, V item)`](../../examples/collections/Dictionary.gv) | `Add(cuts, BinId(7), Inches(13))` inserts a new row. A duplicate fails with `Contract`. |
| [`public Dictionary<K, V> Replace<K, V>(Dictionary<K, V> d, K key, V item)`](../../examples/collections/Dictionary.gv) | Keep the original position. A missing key fails with `Contract`. |
| [`public int Find<K, V>(Dictionary<K, V> d, K key)`](../../examples/collections/Dictionary.gv) | Returns the insertion position starting at zero, or `-1` on a miss. |
| [`public V GetOr<K, V>(Dictionary<K, V> d, K key, V fallback)`](../../examples/collections/Dictionary.gv) | `GetOr(cuts, bin, Inches(2))` needs the fallback only on a miss. A stored zero counts as a hit. |

[BinId](../../examples/collections/inventory/bins/typed/Locations.gv) declares `equality(number);` so two identifiers compare by their validated field. An integer or a `ShelfId` cannot substitute for a `BinId`. Searching an empty dictionary can skip the key entirely. To validate every request, Stock’s lookup demands `bin.number` in its precondition.

For repeated reads, import `FrozenCollections` and use [`public FrozenDictionary<K, V> Freeze<K, V>(FrozenDictionary<K, V> d)`](../../examples/collections/FrozenDictionary.gv). The [indexed key](../../examples/collections/inventory/bins/typed/frozen/Locations.gv) adds `ordinal(number);` for an explicit, lossless conversion to an integer. The caller still passes a `BinId`.

```give
private const FrozenDictionary<BinId, Inches> Saved = Freeze(Load());
```

Here `const` evaluates Stock’s seven-row `Load()` and chooses an index at build time. At runtime `FrozenGetOr` uses that snapshot. `ReplaceFrozen` preserves the index. `AddFrozen` clears it on the new value. Call `Freeze` again to [choose a lookup strategy](Language.md#choose-a-direct-lookup-at-build-time).

### Growing index

Import `Indexes` to [count stock as deliveries arrive](../../examples/collections/inventory/movements/README.md).
Use `bit`, `char`, `sbyte`, `byte`, `short`, `ushort`, `int` or a record
declaring both [equality and an ordinal](Language.md#lossless-integer-codes)
for indexed keys. The position of a key survives replacement and resizing.
Keep the return value of each update. An empty lookup can skip the key.

| Public operation | What to expect |
| --- | --- |
| [`public IndexedDictionary<K, V> EmptyIndex<K, V>()`](../../examples/collections/IndexedDictionary.gv) | Create a new dictionary with `EmptyIndex<BinId, int>()`. |
| [`public int IndexSize<K, V>(IndexedDictionary<K, V> d)`](../../examples/collections/IndexedDictionary.gv) | Return the number of distinct keys. |
| [`public int IndexFind<K, V>(IndexedDictionary<K, V> d, K key)`](../../examples/collections/IndexedDictionary.gv) | Return the first insertion position, starting at zero. A miss gives −1. |
| [`public V GetIndexedOr<K, V>(IndexedDictionary<K, V> d, K key, V fallback)`](../../examples/collections/IndexedDictionary.gv) | Only a missing key needs the fallback under ordinary demand. |
| [`public IndexedDictionary<K, V> AddIndexed<K, V>(IndexedDictionary<K, V> d, K key, V item)`](../../examples/collections/IndexedDictionary.gv) | Add a new position. A duplicate gives `Contract`. |
| [`public IndexedDictionary<K, V> ReplaceIndexed<K, V>(IndexedDictionary<K, V> d, K key, V item)`](../../examples/collections/IndexedDictionary.gv) | Keep the original position. A missing key gives `Contract`. |
| [`public IndexedDictionary<K, V> SetIndexed<K, V>(IndexedDictionary<K, V> d, K key, V item)`](../../examples/collections/IndexedDictionary.gv) | Add or replace the item under this key. |
| [`public K IndexedKeyAt<K, V>(IndexedDictionary<K, V> d, int position)`](../../examples/collections/IndexedDictionary.gv) | Read the stored key, with `Bounds` for an invalid position. |
| [`public V IndexedValueAt<K, V>(IndexedDictionary<K, V> d, int position)`](../../examples/collections/IndexedDictionary.gv) | Read the corresponding value, with `Bounds` for an invalid position. |
| [`public IndexedDictionary<K, V> ReplaceIndexedAt<K, V>(IndexedDictionary<K, V> d, int position, V item)`](../../examples/collections/IndexedDictionary.gv) | Replace the value at an existing insertion position. An invalid position gives `Contract`. |

A position by itself carries no dictionary identity. Use `ReplaceIndexedAt`
for a position from the same snapshot. For a read followed by an update,
you can keep the search result and the original dictionary together.

### Update an entry

[Group parcels by dock](../../examples/collections/receiving/README.md)
uses one search for each arrival. `IndexEntry<K, V>` holds the original
dictionary, the key and its lookup result. Its fields are private.

| Public operation | What to expect |
| --- | --- |
| [`public IndexEntry<K, V> OpenIndexed<K, V>(IndexedDictionary<K, V> d, K key)`](../../examples/collections/IndexedDictionary.gv) | Search by integer or declared ordinal. |
| [`public IndexEntry<string, V> OpenName<V>(IndexedDictionary<string, V> d, string key)`](../../examples/collections/IndexedDictionary.gv) | Search by exact text. |
| [`public IndexEntry<ulong, V> OpenWord<V>(IndexedDictionary<ulong, V> d, ulong key)`](../../examples/collections/IndexedDictionary.gv) | Keep all 64 bits of the key. |
| [`public bool EntryHasValue<K, V>(IndexEntry<K, V> entry)`](../../examples/collections/IndexedDictionary.gv) | Distinguish a stored zero from a missing key. |
| [`public V EntryOr<K, V>(IndexEntry<K, V> entry, V fallback)`](../../examples/collections/IndexedDictionary.gv) | Request the fallback only on a miss in ordinary code. |
| [`public V EntryValue<K, V>(IndexEntry<K, V> entry)`](../../examples/collections/IndexedDictionary.gv) | Read the value in the saved dictionary. A missing key gives `Contract` when demanded. |
| [`public IndexedDictionary<K, V> SetEntry<K, V>(IndexEntry<K, V> entry, V item)`](../../examples/collections/IndexedDictionary.gv) | Add a missing row or replace the existing value in the saved dictionary. |

```give
var row = OpenName(table, word.text);
table = SetEntry(row, EntryOr(row, 0) + 1);
```

Two calls to `SetEntry` on the same entry both start from the original
snapshot. Open the next entry on the updated dictionary. Keeping an old
entry alive also keeps that snapshot alive.

The [ledger](../CollectionContracts/Composition/Ledger.gv) stores a
`List<Posting>` per account. Use `EntryOr(row, NewList<Posting>())` to
accept the first batch and `EntryValue(row)` to correct a known account.
An account with no postings still has a row. Correcting a position in
its empty list gives `Bounds`. An unknown account gives `Contract`.
See [the collection checks](../CollectionContracts/Composition/README.md)
for the original and corrected statements.

### Text keys

Import `Indexes` and start with `EmptyIndex<string,int>()` to
[count names](../../examples/collections/words/README.md). The same
`IndexSize`, `IndexedKeyAt` and `IndexedValueAt` read the ordered rows.
The value type can also be a record. The operations below compare exact
spellings and share the growth and collision checks of the numeric index.

| Public operation | What to expect |
| --- | --- |
| [`public int NameFind<V>(IndexedDictionary<string, V> d, string key)`](../../examples/collections/IndexedDictionary.gv) | Return the first insertion position or −1 for a missing key. |
| [`public V GetNameOr<V>(IndexedDictionary<string, V> d, string key, V fallback)`](../../examples/collections/IndexedDictionary.gv) | Under ordinary demand, only a miss requests the fallback. |
| [`public IndexedDictionary<string, V> AddName<V>(IndexedDictionary<string, V> d, string key, V item)`](../../examples/collections/IndexedDictionary.gv) | Insert a new name. A duplicate gives `Contract`. |
| [`public IndexedDictionary<string, V> ReplaceName<V>(IndexedDictionary<string, V> d, string key, V item)`](../../examples/collections/IndexedDictionary.gv) | Update a known name. An absent key gives `Contract`. |
| [`public IndexedDictionary<string, V> SetName<V>(IndexedDictionary<string, V> d, string key, V item)`](../../examples/collections/IndexedDictionary.gv) | Insert a new row or update the value at its existing position. |

### Unsigned 64-bit keys

Use `EmptyIndex<ulong,V>()` and [word operations](../../examples/collections/ids/README.md)
for IDs from zero through 18446744073709551615. The private routing
function takes a remainder. Every candidate check still compares the full
`ulong`. A value of `V` can be a scalar or a supported record.

| Public operation | What to expect |
| --- | --- |
| [`public int WordFind<V>(IndexedDictionary<ulong, V> d, ulong key)`](../../examples/collections/IndexedDictionary.gv) | Return the insertion position or −1 on a miss. |
| [`public V GetWordOr<V>(IndexedDictionary<ulong, V> d, ulong key, V fallback)`](../../examples/collections/IndexedDictionary.gv) | In an ordinary call, demand the fallback only when the key is absent. |
| [`public IndexedDictionary<ulong, V> AddWord<V>(IndexedDictionary<ulong, V> d, ulong key, V item)`](../../examples/collections/IndexedDictionary.gv) | Insert a new key. A duplicate gives `Contract`. |
| [`public IndexedDictionary<ulong, V> ReplaceWord<V>(IndexedDictionary<ulong, V> d, ulong key, V item)`](../../examples/collections/IndexedDictionary.gv) | Replace a known key's value. An absent key gives `Contract`. |
| [`public IndexedDictionary<ulong, V> SetWord<V>(IndexedDictionary<ulong, V> d, ulong key, V item)`](../../examples/collections/IndexedDictionary.gv) | Insert a new key or update the existing row in place in the new value. |

## Numbers, text and bytes

| Import | Public operation | Example |
| --- | --- | --- |
| `Incursa.Parsing` | [`public ParsedInt32 TryParseInt32Strict(string input)`](../TypesBcl/Parsing/Integers.gv) | `"7"` succeeds. `"07"` fails. Check `ok` before `value`. [Parsing policies](../TypesBcl/Parsing/README.md#policy-by-type) |
| `Give.Text` | [`StartCursor`, `ReadChar`, `Advance`, `SpanTo`](../TypesBcl/ScalarText/Cursor.md) | A [field reader](../TypesBcl/ScalarText/checks/FirstField.gv) measures a string in UTF-16 units while stepping over Unicode scalars. |
| `Give.Text` | [`public int Utf16Width(char symbol)`](../TypesBcl/ScalarText/Positions.gv) | `Utf16Width('🎸')` returns 2. |
| `Give.Text` | [`public int IndexOfCharFrom(string text, char delimiter, int start) requires (start >= 0 && start <= CodePointCount(text))`](../TypesBcl/ScalarText/Positions.gv) | Return the first scalar index at or after `start`, or -1. |
| `Give.Text` | [`public bool StartsWithAt(string text, string prefix, int start) requires (start >= 0 && start <= CodePointCount(text))`](../TypesBcl/ScalarText/Positions.gv) | Compare the prefix exactly at scalar position `start`. |
| `Give.Text` | [`public int Utf8ByteCount(string text)`](../TypesBcl/ScalarText/Units.gv) | `"🎸"` occupies four UTF-8 bytes, two UTF-16 code units and one Unicode scalar. [Offset conversions](../TypesBcl/ScalarText/Units.md) |
| `Give.Binary` | [`public bytes WriteVarUInt64(ulong value)`](../TypesBcl/Binary/VarInt.gv) | `WriteVarUInt64(300UL)` emits `AC 02`. [Word and frame examples](../TypesBcl/Binary/README.md#bit-counts-compact-words-and-frames) |
| `Give.Binary` | [`public VarUInt64 ReadVarUInt64(bytes data, int offset)`](../TypesBcl/Binary/VarInt.gv) | Read `value` and use `next` as the absolute offset of the next field. Truncated words fail with `Contract`. |

More worked examples cover [units and checked conversions](../../examples/learn/Temperature/README.md), [calendar months and durations](../TypesBcl/README.md#incursatypes-calendar-and-fixed-duration-subset), [decimal arithmetic](../DecimalChecks/README.md) and [UUIDs](../UuidChecks/README.md).

### JSON string tokens

[Read a label](../TypesBcl/Json/README.md) with `TryParseString` and
write one with `Quote`. Use `Escape` for content inside existing quotes
or `ReadEscape` to consume one escape at a scalar position. A valid
supplementary character occupies 12 scalar positions when written as
two UTF-16 escapes. [Read a fixed hexadecimal field](../TypesBcl/Radix/README.md#padded-hexadecimal-fields)
with `ReadHexWord` or pad a complete unsigned value with `FormatHexUInt64`.

## HTTP and C#

- **Make an outbound request.** Import `Give.Http` and call [`public Response Get(string endpoint, int maximum)`](../TypesBcl/Http/Http.gv), for example `Get("source", 65536)`. The host grants the method and destination and supplies the transport. Check `success` and `status` before using the byte body. A C# caller can [await `GetAsync` or `PostAsync`](../TypesBcl/Http/README.md#calling-the-built-in-client-from-c). Cancellation after sending cannot undo a write.
- **Read from a local supplier.** The [read-enabled desk](../../examples/collections/inventory/bins/typed/frozen/README.md#distinguish-two-zeroes) requires a separate table and explicit approval. Bins 1 and 8 both return zero. Only bin 8 calls the supplier.
- **Serve a calculation.** The [VS Code service walkthrough](../../examples/learn/Units.md) steps through one live POST to a pure integer caller with one library. Multi-library saved tests use a different path. Testing the rack starts no listener.
- **Call Give from C#.** [Return five fields in one call](../../examples/periods/Reschedule.md#get-all-five-fields-in-c), [read a borrowed buffer](../SensorConsumer/README.md) or [write a length-prefixed message into a caller-owned span](../PayloadWriter/README.md#write-a-compact-message).
