# Count stock as deliveries arrive

A warehouse receives several changes per bin. Its counter needs the final
balance of every bin, including bins that returned to zero. Restock needs to
know which shortage to fix first. Both rely on the order in which each bin
first appeared.

[Inventory.gv](Inventory.gv) declares the `BinId`, `Movement` and `Balance`
types and passes a whole `Movement[]` through a growing dictionary. The key
stays a `BinId` throughout. Its owner requires a positive number and declares
both equality and a lossless integer code on that number.

```give
var stock = EmptyIndex<BinId, int>();
foreach (var movement in changes) {
    var bin = movement.bin;
    var previous = GetIndexedOr(stock, bin, 0);
    stock = SetIndexed(stock, bin, previous + movement.change);
}
```

`SetIndexed` inserts a new key or updates the existing position. Each call
returns a new dictionary. Earlier versions remain usable. The final loop
walks the saved positions and returns a `Balance[]`. [Restock.gv](Restock.gv)
imports only Inventory. It gets typed balances directly and stops at the
first negative quantity. Neither module has a string encoding for the rows.

## Try the two callers

From the checkout root, run this block in one shell with the .NET 10 SDK.
The first test calls the library with [whole batches](Inventory.gv.tests.json).
The second uses [Restock's scalar inputs](Restock.gv.tests.json) and the
two verified modules.

```sh
collection=examples/collections
folder="$collection/inventory/movements"
scratch=$(mktemp -d)
./give pack Indexes "$collection/IndexedDictionary.gv" > "$scratch/index.json"
index=$(shasum -a 256 "$scratch/index.json" | cut -d' ' -f1)
./give test --component Inventory.CountStock --module "$scratch/index.json" "$index" "$folder/Inventory.gv"
./give pack --module "$scratch/index.json" "$index" Inventory "$folder/Inventory.gv" > "$scratch/stock.json"
stock=$(shasum -a 256 "$scratch/stock.json" | cut -d' ' -f1)
./give test --package --entry Restock.main --module "$scratch/index.json" "$index" --module "$scratch/stock.json" "$stock" "$folder/Restock.gv"
printf '"3"\n' | ./give run --component Restock.main --module "$scratch/index.json" "$index" --module "$scratch/stock.json" "$stock" "$folder/Restock.gv" -
```

Both sets have seven cases. The last command prints `"1"`. The quotation
marks are part of the CLI format for a Give integer. In the program the
quantity and return value are both `int`.

| Top up each bin by | Bin 7 | Bin 1 | First shortage |
| ---: | ---: | ---: | ---: |
| 0 | −3 | −5 | 7 |
| 3 | 0 | −2 | 1 |
| 5 | 2 | 0 | 0 |

Try all three without rebuilding the modules.

```sh
for input in 0 3 5; do
    printf '"%s"\n' "$input" | ./give run --component Restock.main \
        --module "$scratch/index.json" "$index" --module "$scratch/stock.json" "$stock" \
        "$folder/Restock.gv" -
done
```

Zero is a useful sentinel here because no valid bin has that number. A
negative top-up or an invalid bin gives `Contract`. A balance that no longer
fits in a signed integer gives `Overflow` when demanded.

## How the index grows

[IndexedDictionary.gv](../../IndexedDictionary.gv) stores keys and values
in insertion order. Two private arrays point to the newest row in a bucket
and the preceding row in that bucket. A link contains a row number plus
one, so zero always ends a chain. A separate column holds each key's
integer code for resizing. The [word counter](../../words/README.md)
uses the same storage for text keys.

The first insertion makes seven buckets. The eighth rebuilds the links for
15 buckets, the sixteenth for 31, and so on up to 131,071 buckets. A lookup
uses the integer remainder, adjusts a negative result, then compares the
actual keys along one chain. Seven keys spaced seven apart initially share
a bucket. Resizing splits that chain without moving any entries.

Lookup costs depend on the number of collisions. All keys can share one
bucket. Building a larger index visits the previous rows and the new
buckets. Host budgets and the byte limit of each immutable column still
apply. For a table known at build time, compare the
[frozen rack](../bins/typed/frozen/README.md). The
[checks](../../../../Experiments/DictionaryExamples/IndexedChecks.cs)
measure visits, verify old snapshots and compare both execution modes
against totals calculated independently.
