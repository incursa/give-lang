# Edit a typed array

Import [Give.ArrayEdits](../../examples/collections/ArrayEdits.gv) to
insert an item, remove one or replace a range. Each operation returns a
new array value. The original remains usable.

```give
var items = Append(Append(int[](), 10), 30);
var inserted = InsertItem(items, 1, 20);
var prefix = CopyItems(inserted, 0, 2);
var revised = SpliceItems(inserted, 1, 1, prefix);
var shorter = RemoveItem(revised, 0);
```

Here `items` holds 10 and 30. The insertion puts 20 between them. Replacing
that one item with the prefix gives 10, 10, 20, 30. Removing the first
item leaves 10, 20, 30.

## Positions and ranges

* `CopyItems(items, first, length)` returns the requested items in order.
* `SpliceItems(items, first, length, replacement)` removes that range and
  inserts the replacement at its start. The replacement can be empty,
  longer than the range or the original array itself.
* `InsertItem(items, position, item)` accepts any position from zero
  through the current count. Insertion at the end reuses the full prefix
  without another loop over it. For simple growth, `Append` is sufficient.
* `RemoveItem(items, position)` requires an existing item.

Both range operations accept a zero length at the end. A negative start
or length, a start past the end or a length greater than the remaining
count gives `Contract`. The check uses subtraction after checking the
start, so even an oversized length cannot overflow an end calculation.
An out-of-range read of the resulting array gives `Bounds`.

## Keep parser actions in a dense row

[ActionRows.gv](ActionRows.gv) pairs an [ID set](IdSets.md) with an
array of transitions. Each transition contains a destination and its own
ordered reduction list. For a new token, `CountBefore` gives the insertion
slot. For a known token, `FindId` gives the slot to replace or remove.
Removing an absent token fails with `Contract`. A lookup returns `-1` for
an absent token. Invalid token IDs give `Bounds`.

The caller returns both versions of a row. This is a standalone example
of the table operations with supplied actions. It doesn't generate a
grammar or change the parser.

Run the [focused checks](ArrayEditChecks.cs) from the repository root.

```sh
dotnet build Experiments/DictionaryExamples -c Release -m:1 -nr:false --no-restore
dotnet Experiments/DictionaryExamples/bin/Release/net10.0/DictionaryExamples.dll --filter edits
```

The integer cases compare every valid range of a five-item array with
independent slices. The typed cases compare lookup positions, destinations
and reduction lists with a sorted dictionary before and after edits.
