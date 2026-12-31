# Grow a collection and keep the old version

[ParcelDesk.gv](ParcelDesk.gv) uses a buffer to scan parcels, a stack to correct
the most recent reading and a list for the packing slip. Each `Parcel` has two
integer fields. No host code packs those fields into a number or a string.

From the checkout root with .NET 10, run the [eight saved cases](ParcelDesk.gv.tests.json)
and try a batch of 33 parcels.

```sh
c=examples/collections
set -- --package --entry ParcelDesk.main --source "$c/Sequences.gv" --source "$c/Stack.gv"
./give test "$@" "$c/growth/ParcelDesk.gv"
printf '33\n' | ./give run "$@" "$c/growth/ParcelDesk.gv" -
```

The result is `"172"`. The last parcel weighed 42 grams. The corrected reading
is 80 and the first reading of the next batch is 50. The slip keeps all three.
Change the correction to 81 and run the commands again. The first positive
case should fail with 141 instead of 140, and the new total for 33 should be 173.

## Run the compiled version

From the checkout root, save one pure entry and try it both ways.
The in-memory CIL compiler needs a .NET runtime with dynamic code enabled.

```sh
c=examples/collections
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/parcels.XXXXXX")
./give package --entry ParcelDesk.main "$c/growth/ParcelDesk.gv" \
    "$c/Sequences.gv" "$c/Stack.gv" > "$work/parcels.json"
./give run-columns --interpret "$work/parcels.json" 33
./give run-columns --immutable "$work/parcels.json" 33
```

Both commands print `172`. Try 0 to see a `Contract` failure. The first
command runs the checked program. The second compiles the same package
in memory, including the private records, loops and conditional writes.
It accepts an [integer interface and a subset of pure operations](../../../Experiments/LinearColumnChecks/README.md#in-memory-cil).
The [bitset program](../../bitset/README.md) uses the separate default path.

## Choose a collection

* Use [a stack](../Stack.gv) for nested work. `Push` returns a new stack.
  `Pop` removes the top item if present. `Peek` on an empty stack gives `Bounds`.
* Use [a list](../Sequences.gv) for indexed access. `AddLast` grows it.
  `SetItem` changes an existing position. `ItemAt` uses zero-based indexes.
  `ItemOr` requests its fallback only on a miss under ordinary demand.
* Use a buffer to collect a batch. `Snapshot` returns the written prefix as a
  list. `ToBuffer` starts another branch from that list. Both keep the earlier
  version usable.

```give
var batch = Write(NewBuffer<int>(), 12);
var first = Snapshot(batch);
var revised = SetItem(first, 0, 15);
batch = Write(Reset(batch), 20);
return ItemAt(first, 0) + ItemAt(revised, 0) + ItemAt(Snapshot(batch), 0);
```

This returns 47. Keep the returned value of each update. A reset hides the old
positions and lets later writes reuse them. Like a pop, it can retain old data
up to the previous maximum. Use `NewBuffer<T>()` for a fresh batch if you want
to drop that storage. Earlier snapshots still keep their own data alive.

## Drop unused positions

Keep the spare positions if you expect to fill them again. To keep only
the current values after a large batch, use `TrimStack`, `TrimBuffer`
or `TrimList`. Each returns a new value. Earlier versions stay readable.

```give
var batch = Write(Write(NewBuffer<int>(), 12), 18);
var first = Snapshot(batch);
batch = Write(Reset(batch), 20);
var next = TrimList(Snapshot(batch));
return ItemAt(first, 1) + ItemAt(next, 0);
```

This returns 38. The list in `first` still holds both readings. The new
list needs one position. Trimming an empty or already full collection
skips the copy loop. Otherwise it visits the live prefix once. A trim can
temporarily keep the old storage and the new prefix alive together.
Use it at a boundary where you plan to keep the smaller value. Trimming
after every pop can turn a series of pops into quadratic work.

The [storage checks](../../../Experiments/LinearColumnChecks/README.md#drop-unused-positions)
include a large write that fits after trimming and exceeds the column
limit if it keeps a hidden value.

## Storage and limits

The [runner checks](../../../Experiments/LinearColumnChecks/README.md) compare
shared storage with the ordinary encoded columns. Each field grows independently.
A program that keeps a prior version can still share unchanged pages. The
1 MiB per-column limit and logical work budgets still apply. Large inputs can
reach a budget even when the physical storage fits.

These libraries use ordinary Give templates in the development checkout.
The [API reference](../../../Experiments/DeveloperPreview/Libraries.md#collections)
lists the operations. The example runs as a package with two library imports.
