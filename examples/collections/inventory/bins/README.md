# Look up a cut by bin number

Bin 1 is in stock with a cut of **zero inches**. Bin 2 is unlisted, so the shop supplies a two-inch spare. The distinction matters when the fallback itself might fail.

| Input | What the desk reports | Why |
| --- | --- | --- |
| 1 | 0 | A real zero-length cut |
| 2 | 508 | A missing bin gets the spare |
| 7 | 3302 | Thirteen inches in tenths of a millimetre |
| 12 | Overflow | The cut fits in inches but the conversion overflows |
| 0 or 1000 | Contract | This rack has bin numbers 1 through 999 |

[Desk.gv](Desk.gv) asks [Stock.gv](Stock.gv) for a cut. Only the stock library imports the [dictionary](../../Dictionary.gv), [lengths](../Length.gv) and [bin identifiers](Locations.gv). Its private lookup takes a `BinId`. Passing a `ShelfId` here gives a type error even when both contain the same number.

```give
private int Lookup(Dictionary<int, Inches> cuts, BinId bin)
    requires(bin.number <= 999)
{
    return ToTenths(GetOr(cuts, Key(bin), Inches(2)));
}
```

Constructing a `BinId` requires a positive number. The lookup checks the rack’s upper limit before searching, so even an empty rack must validate the bin. Without that check an empty dictionary could finish without comparing any keys and skip the bin argument entirely.

`Key` projects the validated number for the dictionary’s integer equality test. The stored values keep their `Inches` type. This version of `BinId` has no equality declaration. It can be stored directly, but `Find` would report `GV2089`. To keep identifiers as keys, try [the same desk with Dictionary<BinId, Inches>](typed/README.md). Both versions use the same dictionary source.

## Run the saved cases

Use .NET 10 at the development checkout root. Keep one terminal for the following blocks. The isolated Units Lab supports a single library. This exercise uses four. The commands copy the editable desk and pack the libraries into a temporary directory.

```sh
i=examples/collections/inventory
b="$i/bins"
trial=$(mktemp -d)
cp "$b"/Desk.gv* "$trial/"
printf 'Edit the copies in %s\n' "$trial"
bin_pin() {
    shasum -a 256 "$1" | cut -d' ' -f1
}
./give pack Collections examples/collections/Dictionary.gv > "$trial/map.json"
./give pack Length "$i/Length.gv" > "$trial/units.json"
./give pack Locations "$b/Locations.gv" > "$trial/ids.json"
set -- --module "$trial/map.json" "$(bin_pin "$trial/map.json")" \
       --module "$trial/units.json" "$(bin_pin "$trial/units.json")" \
       --module "$trial/ids.json" "$(bin_pin "$trial/ids.json")"
./give pack "$@" Stock "$b/Stock.gv" > "$trial/stock.json"
set -- --package --entry Desk.main "$@" --module "$trial/stock.json" "$(bin_pin "$trial/stock.json")"
./give test "$@" "$trial/Desk.gv"
```

All 11 [saved cases](Desk.gv.tests.json) should pass in checked and prepared execution. You can try two individual requests in the same terminal.

```sh
printf '1\n' | ./give run "$@" "$trial/Desk.gv" -
printf '2\n' | ./give run "$@" "$trial/Desk.gv" -
```

Expect `"0"` and `"508"`. To try the correction, change `Cut(number)` to `Corrected(number)` in the **copy** of `Desk.gv`. This selects a new dictionary with a twelve-inch cut in bin 12.

```sh
printf '12\n' | ./give run "$@" "$trial/Desk.gv" -
./give test "$@" "$trial/Desk.gv"
```

The run returns `"3048"`. The test fails at **case 5**, which still expects `Overflow`. In the copy of `Desk.gv.tests.json`, change `{"input":"12","failure":"Overflow"}` to `{"input":"12","value":"3048"}`. Run both desks against the same four pins.

```sh
./give test "$@" "$trial/Desk.gv"
./give test "$@" "$b/Desk.gv"
```

Both should pass. The original desk still sees the oversized cut. The [stock module](../../../../Experiments/LanguageChecks/Modules.md#imported-record-elements) uses experimental v38. The desk runs as a pure retained entry package.

## Index a seven-bin rack

The [second stock library](frozen/Stock.gv) fills four more bins and calls [`Freeze`](../../FrozenDictionary.gv) at build time. The desk stays the same. To see what indexing changes, compare **the same seven cuts** with and without `Freeze`.

Use the same terminal. The first command still uses the original, unedited desk with the three-bin library. It returns `"508"` for bin 6 because there is no entry.

```sh
printf '6\n' | ./give run "$@" "$b/Desk.gv" -
./give pack FrozenCollections examples/collections/FrozenDictionary.gv > "$trial/frozen.json"
cp "$b/frozen/Stock.gv.json" "$trial/"
sed 's/Freeze(Load())/Load()/' "$b/frozen/Stock.gv" > "$trial/Stock.gv"
give_check_seven_bins() {
    local stock_source="$1" stock_file="$2"
    set -- --module "$trial/frozen.json" "$(bin_pin "$trial/frozen.json")" \
        --module "$trial/units.json" "$(bin_pin "$trial/units.json")" \
        --module "$trial/ids.json" "$(bin_pin "$trial/ids.json")"
    ./give pack "$@" Stock "$stock_source" > "$stock_file" || return 1
    set -- --package --entry Desk.main "$@" --module "$stock_file" "$(bin_pin "$stock_file")"
    ./give test "$@" "$b/Desk.gv" || return 1
    printf '6\n' | ./give run "$@" "$b/Desk.gv" -
}
give_check_seven_bins "$trial/Stock.gv" "$trial/seven.json"
give_check_seven_bins "$b/frozen/Stock.gv" "$trial/indexed.json"
```

Both seven-bin versions pass the original 11 cases and return `"2147483640"` for bin 6. That cut is 8,454,660 inches long. The next inch would overflow. The new answer comes from adding stock. Freezing lets the program find a row by offset without scanning the keys. Bin 2 is still a gap, so it still gets the spare.

Next, [ask a supplier only for a missing bin](supply/README.md). Keep the four libraries fixed and change one line in the desk to receive a zero-length cut.

The [comparison tests](../../../../Experiments/GenericForeachChecks/InventoryChecks.FrozenBins.cs) also cover a short list that keeps scanning and eight keys that start at the same hash slot. They check lookup steps, insertion order and replacement. These observations give no elapsed-time comparison.
