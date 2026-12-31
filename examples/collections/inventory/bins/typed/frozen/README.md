# Index a rack by typed bin identifier

[Stock](Stock.gv) stores a `FrozenDictionary<BinId, Inches>`. The dictionary, keys, values and row order stay typed. The [existing implementation](../../../../FrozenDictionary.gv) computes the index with explicit `(int)` casts on its generic key. The key owner [Locations](Locations.gv) supplies that operation.

```give
public record BinId { int number; equality(number); ordinal(number); requires Valid; }
```

The two declarations answer different questions. `equality(number)` compares two validated bin identifiers. `ordinal(number)` lets an explicit `(int)bin` produce the exact value of that same field. Distinct identifiers must have distinct codes. Give checks the entire field type, including values never used by this rack. You still cannot pass a shelf identifier or an integer where a bin is expected.

```give
var cuts = StartFrozen<BinId, Inches>();
cuts = AddFrozen(cuts, BinId(1), Inches(0));
cuts = AddFrozen(cuts, BinId(7), Inches(13));
```

For seven entries between 1 and 12, `Freeze(Load())` computes twelve offsets at build time. The first offset is 1 for the first stored row, whose cut is zero inches. The second offset is 0 for a missing bin. Lookup checks the range before subtracting the lower bound. The [search rules](../../../../../../Experiments/DeveloperPreview/Language.md#choose-a-direct-lookup-at-build-time) still select a scan or a bounded hash table for sparse racks.

## Run the same two callers

Use .NET 10 at the development checkout root. Keep one terminal for all steps. Only the last exercise needs the local supplier table.

```sh
i=examples/collections/inventory
b="$i/bins"
t="$b/typed/frozen"
trial=$(mktemp -d)
rack_pin() { shasum -a 256 "$1" | cut -d' ' -f1; }
./give pack FrozenCollections examples/collections/FrozenDictionary.gv > "$trial/map.json"
./give pack Length "$i/Length.gv" > "$trial/units.json"
./give pack Locations "$t/Locations.gv" > "$trial/ids.json"
set -- --module "$trial/map.json" "$(rack_pin "$trial/map.json")" \
       --module "$trial/units.json" "$(rack_pin "$trial/units.json")" \
       --module "$trial/ids.json" "$(rack_pin "$trial/ids.json")"
./give pack "$@" Stock "$t/Stock.gv" > "$trial/stock.json"
set -- "$@" --module "$trial/stock.json" "$(rack_pin "$trial/stock.json")"
./give test --package --entry Desk.main "$@" "$b/Desk.gv"
./give test --package --entry Counter.main "$@" "$b/typed/Counter.gv"
printf '12\n' | ./give run --package --entry Counter.main "$@" "$b/typed/Counter.gv" -
```

Expect 11 cases for [Desk](../../Desk.gv) and five for [Counter](../Counter.gv). The last request returns `"2"`. `FrozenFind` gives the zero-based position and `FrozenKeyAt` returns a `BinId` that must equal the requested identifier. Converting the value at that position would overflow. Finding the position never needs that conversion.

## Distinguish two zeroes

The [supplier desk](../../supply/Desk.gv) offers a fallback from a [local table](../../supply/Desk.gv.reads.json). Copy it to the scratch folder and inspect the binding before granting a read.

```sh
cp "$b"/supply/Desk.gv* "$trial/"
set -- --package --entry Desk.main "$@" --table "$trial/Desk.gv.reads.json"
./give inspect "$@" "$trial/Desk.gv"
```

Check the four module digests, source, table and entry. The single read must be `host.Desk.Supplier(int) → int` on `Give.Local.Table`, with package digest starting `da3d7ab8`. If you approve this exact binding, compare the reported grant with the one below.

```sh
grant=6ee048072a1fe9e765d191a31d30f3f264052c145358340a456d46980206d7d9
./give test "$@" --allow-read "$grant" "$trial/Desk.gv"
for bin in 1 8 2; do
    printf '%s\n' "$bin" | ./give run "$@" --allow-read "$grant" "$trial/Desk.gv" -
done
```

| Bin | Answer | Supplier calls | Reason |
| --- | --- | --- | --- |
| 1 | 0 | 0 | A zero on the rack skips the fallback |
| 8 | 0 | 1 | The bin is missing and the table supplies zero |
| 2 | 1270 | 1 | A five-inch spare |

The ten checked and prepared cases verify answers. The [supplier tests](../../../../../../Experiments/GenericForeachChecks/InventoryChecks.Supplier.cs) also count calls and hold replies pending. A missing table row is a host error. A negative reply fails the length contract. Invalid bins fail before any request.

To combine this stock with two independent supplier calls, shared packing calculations and two writes, run [two cuts and one ledger](../../../../../../Experiments/WorkerChecks/Dispatch.md).

## Receive a zero-length delivery

Change the copy only. The call to `AddFrozen` creates a new dictionary with an eighth bin and clears the old offsets. The old approval no longer applies.

```sh
sed 's/arrived = false/arrived = true/' "$b/supply/Desk.gv" > "$trial/Desk.gv"
./give inspect "$@" "$trial/Desk.gv"
```

Review the new binding. The same table and operation are required, with package digest starting `b032212c`. If approved, compare the new grant, update the one prediction and rerun.

```sh
grant=9798bb2a1bd10183a2517b94973f74f229069882d37e19df3b09fd442df29eba
sed 's/"input":"2","value":"1270"/"input":"2","value":"0"/' \
    "$b/supply/Desk.gv.tests.json" > "$trial/Desk.gv.tests.json"
./give test "$@" --allow-read "$grant" "$trial/Desk.gv"
printf '2\n' | ./give run "$@" --allow-read "$grant" "$trial/Desk.gv" -
```

Bin 2 now returns `"0"` with no supplier call. Bin 8 still calls once. The packed stock and the table have not changed.
