# Use a bin identifier as a dictionary key

The cut in bin 1 is zero inches long. Bin 2 is missing. Bin 12 has a cut too large to convert. Can you find its position without converting the cut?

[Locations.gv](Locations.gv) says what makes two bin identifiers equal. Only the record owner makes that choice.

```give
public record BinId { int number; equality(number); requires Valid; }
```

[Stock.gv](Stock.gv) imports the [ordinary dictionary](../../../Dictionary.gv) and keeps both types. The first call specifies the types because the dictionary is empty. The remaining calls infer them.

```give
var cuts = Empty<BinId, Inches>();
cuts = Add(cuts, BinId(1), Inches(0));
cuts = Add(cuts, BinId(7), Inches(13));
return Add(cuts, BinId(12), Inches(8454661));
```

`GetOr(cuts, bin, Inches(2))` uses the spare only on a miss. `Find(Saved, bin)` returns a zero-based position or −1. `KeyAt(Saved, index) == bin` compares two validated identifiers. Replacing a cut by `BinId(12)` preserves that position and leaves the original dictionary intact. Inserting a duplicate or replacing a missing key fails with `Contract` when demanded.

The constructor requires a positive number. The rack lookup also requires `bin.number <= 999`. That precondition forces validation even on an empty rack, where the search itself needs no key. The position query only asks whether the identifier occurs.

## Run both callers

From the development checkout root with .NET 10, keep the same terminal for these commands. They pack the three dependencies and one stock library into a fresh directory. No supplier or table is needed.

```sh
i=examples/collections/inventory
b="$i/bins"
t="$b/typed"
trial=$(mktemp -d)
bin_pin() { shasum -a 256 "$1" | cut -d' ' -f1; }
./give pack Collections examples/collections/Dictionary.gv > "$trial/map.json"
./give pack Length "$i/Length.gv" > "$trial/units.json"
./give pack Locations "$t/Locations.gv" > "$trial/ids.json"
set -- --module "$trial/map.json" "$(bin_pin "$trial/map.json")" \
       --module "$trial/units.json" "$(bin_pin "$trial/units.json")" \
       --module "$trial/ids.json" "$(bin_pin "$trial/ids.json")"
./give pack "$@" Stock "$t/Stock.gv" > "$trial/stock.json"
set -- "$@" --module "$trial/stock.json" "$(bin_pin "$trial/stock.json")"
./give test --package --entry Desk.main "$@" "$b/Desk.gv"
./give test --package --entry Counter.main "$@" "$t/Counter.gv"
```

Expect 11 cases for the [original desk](../Desk.gv) and five for the [counter](Counter.gv), each checked and prepared. Try a missing bin and the oversized cut.

```sh
printf '2\n' | ./give run --package --entry Desk.main "$@" "$b/Desk.gv" -
printf '12\n' | ./give run --package --entry Counter.main "$@" "$t/Counter.gv" -
```

The desk returns `"508"` tenths of a millimetre for the spare. The counter returns `"2"` for the third key. In the desk, that same bin 12 gives `Overflow`. Try a correction in a copy.

```sh
cp "$b/Desk.gv.json" "$trial/"
sed 's/Cut(number)/Corrected(number)/' "$b/Desk.gv" > "$trial/Desk.gv"
printf '12\n' | ./give run --package --entry Desk.main "$@" "$trial/Desk.gv" -
```

Expect `"3048"` for the corrected twelve-inch cut. To try a type error, replace the first `BinId(1)` with `ShelfId(1)` in a copy of Stock.gv and repeat the Stock pack command with just the three dependency pins. Give rejects the mismatched key at `Add`. Removing the equality declaration and repacking Locations requires a fresh pin. Rebuilding Stock with it reports `GV2089`.

[Record equality](../../../../../Experiments/DeveloperPreview/Language.md#record-equality) supplies comparison only. To keep the key typed in the [frozen index](../../../FrozenDictionary.gv), [declare a lossless code and run the supplier desk](frozen/README.md). The original [numeric projection](../README.md#index-a-seven-bin-rack) remains available.
