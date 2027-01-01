# Reusable collections in Give

[Keep the first occurrence of a key](../../Experiments/DictionaryExamples/Builders.md#remember-the-first-occurrence)
with `EnsureEntry` in [Indexes](IndexedDictionary.gv). Use its insertion
position as a local identifier. A repeated key keeps its original value.

[Look up a name in nested scopes](../../Experiments/DictionaryExamples/Builders.md#look-up-a-local-name)
with [Give.NameTables](NameTable.gv). Enter a level, define or update local
values and leave the level to restore the outer table.

[Index scoped bindings by ID](../../Experiments/DictionaryExamples/Slots.md)
with [Give.SlotMaps](SlotMap.gv). Look up an interned name by its ID,
update its current value and rewind a whole group of scopes.

[Build a tree from postorder rows](../../Experiments/DictionaryExamples/Builders.md#build-a-tree-from-postorder-rows)
with [Give.Forests](Forest.gv). Each row supplies a typed value and a direct
child count. Read the children in order, copy or replace a subtree and keep
the original version available.

[Order tasks with prerequisites](../../Experiments/DictionaryExamples/Dependencies.md)
with [Give.Dependencies](Dependencies.gv). Keep insertion numbers stable,
resolve forward references and report blocked tasks before publishing an order.

[Use a compact set of IDs](../../Experiments/DictionaryExamples/IdSets.md)
with [IdSets](IdSets.gv). Each bit represents a number from 0 through 31.
Find its slot in an ordered table or recover the ID at a given slot.

[Insert, remove or splice typed items](../../Experiments/DictionaryExamples/ArrayEdits.md)
with [Give.ArrayEdits](ArrayEdits.gv). Keep the original array and apply
an edit to a new version, including edits that reuse the original as input.

[Look up a league fixture](../../Experiments/DictionaryExamples/Fixtures.gv)
by home and away team. Import `PairCollections` from
[PairDictionary.gv](PairDictionary.gv) and start with `EmptyPairs<K, V>()`.
Both parts of the ordered key have type `K`. A linear search compares each
part by its declared equality, so reversing the teams selects the return
fixture. The value can be a record with no equality declaration.

`FindPair` returns the zero-based insertion position or `-1`.
`GetPairOr` uses the fallback only on a miss. `AddPair` rejects a duplicate
and `ReplacePair` rejects a missing pair with `Contract`. Both return a new
dictionary. Replacement preserves the position and `PairCount`.
Run the dictionary examples with `--filter pairs` to check these rules.

[Route print jobs](buckets/README.md) with `Give.Buckets`. Each station
gets a queue of tickets and each ticket can have a different number of notes.

[Group parcels by dock](receiving/README.md). Store a different number of tags in each dictionary row and send the typed shipments to a second Give module.

[Look up a parcel](ids/README.md) by a full unsigned 64-bit ID. Distinguish adjacent IDs above 2⁵³ and replace a value without changing a colliding key.

[Count words](words/README.md) with an immutable text index. Two different spellings can have the same bucket code and keep separate counts.

[Count stock as deliveries arrive](inventory/movements/README.md). Update a growing index by `BinId` and pass the ordered balances to a second module. A zero balance keeps its original position.

[Close the day’s sales](orders/README.md). Pass a whole table of typed orders to a Give function. Compare a normal batch with a credit and inspect why their schedules differ.

[Price an assembly](assembly/README.md). Give each part a typed reference to earlier parts. Reject cycles and share the cost of a subassembly without recursive calls.

[Give each token its own trivia](trivia/README.md). Walk a token array, remove some whitespace and measure the original and updated results across two libraries.

[Pass a report between modules](batches/README.md) with a reading array and a warning array inside a batch. Read the original report after correcting one row.

Try the [parcel desk](growth/README.md) to use a list, a buffer and a record stack together.
[Sequences.gv](Sequences.gv) provides `Give.Sequences`. Save a batch with `Snapshot(buffer)` and keep writing to the original or to a branch made with `ToBuffer(items)`.

[Stack.gv](Stack.gv) provides `Give.Stacks`. A caller can use an ordinary record as a frame.

```give
var stack = Empty<Frame>();
stack = Push(stack, Frame(100003, 2));
var current = Peek(stack);
stack = Pop(stack);
```

`Depth(stack)` returns the logical size. Popping an empty stack returns it unchanged.
Peeking at an empty stack fails with `Bounds` even when the storage still holds an old frame.
A push after a pop uses `ReplaceAt` to reuse that position. A push past the previous maximum uses
`Append`. Existing values remain valid. Popped elements can stay in the backing array until
replacement, and updating an immutable array can copy data. See the [frame checks](../../Experiments/SelfHosting/StackChecks.gv).

[Count distinct bins on a picking route](sets/README.md) with `Set<BinId>`. Repeated picks keep their first position, and an insertion preserves the original set.

[Build a meter display and a two-entry service](readings/README.md) from the same library. A helper in one source file finds the last item in a generic series. A second file supplies the private record type and the public operations.

[FrozenDictionary.gv](FrozenDictionary.gv) chooses an offset index for dense integer or character keys. Build [a decoder](../fastid/frozen/README.md) or [look up rates](../../Experiments/DeveloperPreview/Language.md#choose-a-direct-lookup-at-build-time) with zero runtime loop visits. The index is a private field. `Freeze` here is a library function that chooses a read layout. Both indexed and unindexed versions are ordinary immutable Give values. The [external table commands](../tables/README.md) handle a separate storage format.

[Dictionary.gv](Dictionary.gv) stores ordered key and value pairs. Try the [tariff walkthrough](../../Experiments/DeveloperPreview/Language.md#use-a-dictionary-in-two-programs) for insertion and replacement, [use a typed bin identifier as the key](inventory/bins/typed/README.md) or [build the FastId decoder](../fastid/dictionary/README.md) from the encoder alphabet. All three applications import the same source. [Series.gv](../../Experiments/ArrayExamples/Series.gv) shows how to grow a single sequence.

## Sparse integer and character keys

[HashTariffs.gv](../../Experiments/DictionaryExamples/HashTariffs.gv) stores a zero fee at the minimum integer and a different fee at the maximum. The remaining keys include a cluster that wraps through slot zero. For sparse inputs with 8 through 256 keys, `Freeze` allocates `2 * count + 1` offsets. The library uses the signed remainder and adds the table width for a negative result. Probing checks the original key, wraps at the end and stops at a gap. At most `count + 1` positions suffice because there are only `count` occupied cells. Unindexed inputs still use ordered search.

~~~sh
mkdir -p tmp
d=$(mktemp -d tmp/hash-fees.XXXXXXXX)
./give package --specialize --entry HashTariffs.Quote examples/collections/FrozenDictionary.gv Experiments/DictionaryExamples/HashTariffs.gv > "$d/quote.json"
./give serve "$d/quote.json" --checked <<'QUOTES'
{"id":"zero","entry":"HashTariffs.Quote","args":["-2147483648","-1"]}
{"id":"last","entry":"HashTariffs.Quote","args":["99","-1"]}
{"id":"gap","entry":"HashTariffs.Quote","args":["124","888"]}
QUOTES
~~~

Expect `0`, `55` and `888`. Change the final fallback to `-1` and the missing key fails its contract. The two hits never demand that fallback. [The checks](../../Experiments/DictionaryExamples/HashChecks.cs) also call the same builder at runtime. Worst-case lookup is linear. Copying on repeated insertion and colliding probes can make construction quadratic. There is no allocation based on the distance between extreme signed keys.

## An eight-place collection

[Page.gv](Page.gv) is a reusable Give library. The record holds eight values of the same type. The author chose the capacity, field names, index tests and behavior on a miss. `At<T>` demands the fallback only for an index outside 0 through 7. `With<T>` produces a new page and leaves the original intact. An out-of-range change ignores its replacement. Both operations work in a constant initializer and at runtime.

The [inventory lesson](inventory/README.md) uses this file without changing it. A second library defines `Inches`, and the application stores a private `Page<Inches>`. The lookup returns the same unit that the conversion accepts. Try both library pins and a replacement with `With`. Then [reuse the lookup](inventory/reuse/README.md) through an intermediate library.

If cuts arrive later, [append a ninth cut](inventory/grow/README.md) without changing the original eight. If the rack uses bin numbers, [look up a cut by bin](inventory/bins/README.md). A bin containing a zero-length cut should give a different answer from a missing bin.

## Read shipping prices

Use .NET 10 from the repository root. The [consumer](../../Experiments/SharedExamples/Shipping.gv) imports `Give.Collections`. It stores names in `Page<string>` and prices in `Page<Rate>`. Its own validator checks each price and delivery time before publication.

```sh
d=$(mktemp -d)
./give package examples/collections/Page.gv Experiments/SharedExamples/Shipping.gv > "$d/prices.json"
./give serve "$d/prices.json" --checked <<'REQUESTS'
{"id":"free","entry":"Shipping.Quote","args":["pickup"]}
{"id":"missing","entry":"Shipping.Quote","args":["unknown"]}
REQUESTS
```

Expect `"0"` for pickup and `"-1"` for a miss. Try `rail` and `train` for prices of 230 and 270. Those names access the old and updated entries. The [measurement example](../../Experiments/SharedExamples/README.md) updates a sensor reading instead.

## Pin a library

The [manifest](Page.gv.json) selects the current source profile. Keep it next to the library when packing. Use the same temporary directory as above.

```sh
./give pack Give.Collections examples/collections/Page.gv > "$d/page.json"
pin=8f4d8a3282b6fe8b110ccec41ffa3bf550458a291fd47718b352858f77cb883a
./give package --module "$d/page.json" "$pin" Experiments/SharedExamples/Shipping.gv > "$d/sealed.json"
cmp "$d/prices.json" "$d/sealed.json"
```

The pin covers the entire `give.module.v12` artifact, including source whitespace. Changing the library requires a fresh review. Compiling this exact source and consuming its sealed version produce identical executable bytes. Only the client exports runtime entries. The client selects concrete element types and gives each private layout a name. This lets the [FastId decoder](../fastid/shared/README.md) import the same file and compute its own `Page<int>` constants.

For the source restrictions, see [Import a collection](../../Experiments/DeveloperPreview/Language.md#import-a-collection) and the [import checks](../../Experiments/GenericImports/README.md). The API covers fixed capacity. Adding a ninth slot would require changing the record and both operations.
