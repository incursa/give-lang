# Building a typed table

`FrozenCollection.CreateMany` writes one ordinary GIVETB01 frame. Each slot covers one complete GIVECOL1 collection. Use this path to bind several typed collections to the same [closed reader](README.md#opt-in-closed-readers). Passing a single source produces the same bytes, reference and pin as `FrozenCollection.Create` for the same input.

```csharp
using Monad.Computation.Frozen;

var text = FrozenShape.Scalar("text");
var number = FrozenShape.Scalar("int");
var prices = new FrozenSource(FrozenCollectionSchema.Map(text, number), 2,
    [new("east", 7), new("west", 9)]);
var tags = new FrozenSource(FrozenCollectionSchema.Set(text), 1, [new("sale")]);
using var frame = new MemoryStream();
var index = FrozenCollection.CreateMany(frame, [prices, tags, prices]);
frame.Position = 0;
var table = FrozenTable.Load(frame, index.Pin, new());
var west = FrozenCollection.Open(table, 2, index.ReferenceAt(2), prices.Schema);
if (west.TryGet("west", out var price)) Console.WriteLine(price);
```

This example trusts its own producer. Approve deployment pins and the slot schema vector independently of the input frame. Structural data cannot prove a consumer's predicates.

## Order and ownership

The builder snapshots the source vector before it opens an enumerator. It visits producers in first-slot order. Each distinct `FrozenSource` object must yield exactly its declared count. The writer checks for end of input and disposes the enumerator on success or failure. Slots that reference the same object share one enumeration. Two separate objects, even equal records using the same enumerable, each require one enumeration. Reuse the source object for one-shot inputs.

Arrays preserve position and duplicates. Maps and sets use the existing canonical encoded-key ordering and reject duplicate keys. The frame stores one blob per distinct digest and preserves slot order and multiplicity. An empty vector writes an empty table. A closed query still needs at least one slot.

## Admission and memory

The per-collection limits bound row count and encoded window bytes including the 44-byte header. The table limits apply across the call.

| Limit | Charge |
| --- | --- |
| Bindings | Every slot, including aliases |
| BuildBytes | One encoded window per distinct source object, even if two producers yield equal content |
| ReferencedBytes | Every occurrence of each window |
| Blobs, StoredBytes | Distinct canonical payloads after deduplication |
| BlobBytes | Each individual payload |

Before enumeration the builder checks declared counts, shape widths, minimum payload bytes and all known aggregate lower bounds. Different type IDs or counts require distinct blobs. Equal headers can still yield different bytes. Variable rows leave space for later rows and producers. Each finished payload updates exact totals before the next producer begins. Structural limits and host policy remain separate. No frame bytes are written before all producers have succeeded.

The writer stages encoded bytes so it can emit the digest-ordered directory first. It retains one buffer per distinct payload and reuses it through private streams. Fixed-width collections can reserve the exact payload length. Variable-width buffers may have spare capacity. Sorting uses row offsets and, for reordered keys, a second buffer for the current collection. Logical quotas exclude buffer capacity, temporary leaf encodings, producer-owned memory, metadata and destination storage.

Use `Stream.Null` to compute the exact index and pin without retaining earlier payloads or transferring a frame. It still enumerates, encodes, validates, hashes and charges the producers. For known-count arrays the header and order are known up front. The encoder hashes complete prefixes and reuses the staging buffer. Fixed-width rows fit in 64 KiB chunks. Variable rows may extend a chunk by one bounded row, and the buffer can have spare capacity. Each byte of a flushed prefix still counts toward the same limits. Sets and maps still stage all rows for sorting. Single-source `Create` has no declared count and also stages the payload. A subsequent real write is a new build and needs fresh or replayable sources.

Use a fresh private writable stream. Cancellation is cooperative between producers, rows, comparisons and transfer chunks. It cannot interrupt blocking user code or I/O. The caller owns the stream and must discard partial output on a transfer failure. Publish only on success.

## Storage examples

These counts cover array contents and staging capacity. Object headers, scalar temporaries, the resident table, and destination storage are separate.

* Opening a complete 4,096-element int array avoids a 16,428-byte payload copy and 32,768 bytes of row offsets. Validation still reads every row. Opening the same array as a proper slice saves only the offsets.
* Describing 65,536 int values through two slots referencing one source stages 65,536 bytes instead of 262,188. The index still reports 262,188 stored bytes and 524,376 referenced bytes.
* Inline `OwnedColumn` updates always return independent arrays. A same-width `Set` can reuse a private scan or debit snapshot. An unmetered integer input belongs to its caller and still needs a fresh output. An unmetered bytes value can copy directly into that output. With a meter, the value is captured before the output debit can change it.
* Fixed scalar writes encode a word on the stack. Appending 512 ints avoids 512 stream wrappers but still produces 547,840 bytes of array contents across 512 snapshots. The last array occupies 2,092 bytes. Repeated immutable append still copies a growing prefix. Use a single producer for bulk construction when intermediate snapshots are unnecessary.
