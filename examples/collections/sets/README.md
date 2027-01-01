# Count distinct bins on a picking route

The morning list has four picks in bins 7, 12, 7 and 1. The picker can visit
bin 7 once. [Picking.gv](Picking.gv) builds a `Set<BinId>` at compile time.
Its three members stay in order of first appearance, so the route is 7, 12, 1.
Run time supplies one more pick.

```give
public int main(int next) {
    var route = Insert(Morning, BinId(next));
    return SetSize(route);
}
```

Adding 7 again keeps three stops. Adding 8 gives four stops. The original
`Morning` always has three. Zero fails with `Contract` because the
[bin owner](../inventory/bins/typed/Locations.gv) requires positive numbers.

## Run the saved cases

Use the development checkout with .NET 10. The first command checks whether
your compiler supports equality in a helper with one type parameter.
Older compilers can recognize the set's `give.module.v29` format and still
reject the comparison in `ArrayContains<T>`. The [seven cases](Picking.gv.tests.json)
then test both editable libraries with duplicates, new stops and invalid inputs.

```sh
s=examples/collections/sets
ids=examples/collections/inventory/bins/typed/Locations.gv
./give check --pack Give.Sets "$s/Set.gv"
./give test --package --entry Picking.main --source "$s/Set.gv" --source "$ids" "$s/Picking.gv"
```

To reuse those exact versions, keep the same terminal and pack both libraries.
Run the cases again, then supply your own numbers.

```sh
trial=$(mktemp -d)
set_pin() { shasum -a 256 "$1" | cut -d' ' -f1; }
./give pack Give.Sets "$s/Set.gv" > "$trial/set.json"
./give pack Locations "$ids" > "$trial/ids.json"
set -- --module "$trial/set.json" "$(set_pin "$trial/set.json")" \
       --module "$trial/ids.json" "$(set_pin "$trial/ids.json")"
./give test --package --entry Picking.main "$@" "$s/Picking.gv"
printf '7\n' | ./give run --package --entry Picking.main "$@" "$s/Picking.gv" -
printf '8\n' | ./give run --package --entry Picking.main "$@" "$s/Picking.gv" -
```

Expect seven cases in both checked and prepared modes, then `"3"` and `"4"`.

## Reuse the library

Import `Give.Sets` to call [Set.gv](Set.gv). Give infers the element type
from arrays and nonempty calls. An empty set needs an explicit type argument.

| Operation | What it does |
| --- | --- |
| `EmptySet<int>()` | Starts an empty set of integers. |
| `Insert(values, item)` | Appends a new member or keeps the existing position on a duplicate. |
| `ToSet(items)` | Inserts every element of an array from left to right. |
| `SetSize(values)` | Counts distinct members. |
| `MemberAt(values, i)` | Returns the member at zero-based position `i`. An invalid position fails with `Bounds`. |
| `Contains(values, item)` | Compares members in order and stops at the first match. |
| `ArrayContains(items, item)` | Runs the same search on a caller's array. |

This library uses a linear scan. Building a set of many distinct values can
take a quadratic number of comparisons. The search helper is public because
Give’s template libraries export all their functions. The field `items` and
the set constructor stay private to the library.

Comparison uses the element type’s [equality rule](../../../Experiments/DeveloperPreview/Language.md#record-equality).
On an empty set, `Contains(EmptySet<BinId>(), BinId(0))` returns false.
There is no comparison, so the unused search key never runs its validator.
Inserting that same key into an empty set and requesting the size fails with
`Contract`. The [executable checks](../../../Experiments/GenericForeachChecks/InventoryChecks.Sets.cs)
also cover missing equality, wrong record types and the first failing pick.
