# Append a ninth cut

The [rack](../README.md) started with eight lengths. A new cut measures 13 inches. Keep the original stock and add the new cut at index 8.

[Stock.gv](Stock.gv) uses the unchanged [Series library](../../../../Experiments/ArrayExamples/Series.gv) and [Length library](../Length.gv). `Load` builds the first eight cuts at compile time. The application extends that series when it runs.

```give
private const Series<Inches> Saved = Load();

private Series<Inches> Extended() {
    return Push(Saved, Inches(13));
}
```

The element type is `Length.Inches`. A replacement in `Millimetres` fails to compile even though each record contains one integer.

## Try it

Use .NET 10 at the root of the development checkout. This example uses two imports. The isolated Units Lab supports one.

```sh
i=examples/collections/inventory
app="$i/grow/Stock.gv"
d=$(mktemp -d)
./give pack Length "$i/Length.gv" > "$d/length.json"
./give pack Collections Experiments/ArrayExamples/Series.gv > "$d/series.json"
length=$(shasum -a 256 "$d/length.json" | cut -d' ' -f1)
series=$(shasum -a 256 "$d/series.json" | cut -d' ' -f1)
set -- --module "$d/length.json" "$length" --module "$d/series.json" "$series"
./give test --package --entry Stock.main "$@" "$app"
printf '8\n' | ./give run --package --entry Stock.main "$@" "$app" -
```

Expect 14 [saved cases](Stock.gv.tests.json) to pass in checked and prepared execution, then `"3302"` for the new length. Each inch measures 254 tenths of a millimetre. Try `4` in place of `8`. Only converting that long cut overflows. The next lookup of slot 8 still succeeds.

## Check both sizes

Keep the same terminal and run the second entry. Version 0 refers to the saved series. Version 1 adds the new cut.

```sh
printf '1\n' | ./give run --package --entry Stock.Size "$@" "$app" -
printf '0\n' | ./give run --package --entry Stock.Size "$@" "$app" -
```

The answers are `"9"` and `"8"`. The original series still contains eight cuts.

## Choose how to handle a missing cut

Try slot 9 in the original program and a copy.

```sh
cp "$app" "$app.json" "$d/"
printf '%s\n' "$d/Stock.gv"
```

In the printed copy, replace the body of `main` with this statement and save.

```give
return ToTenths(Extended().values[slot]);
```

```sh
printf '9\n' | ./give run --package --entry Stock.main "$@" "$app" -
printf '9\n' | ./give run --package --entry Stock.main "$@" "$d/Stock.gv" -
```

Both commands are expected to report a failure. The first program uses `Read` with a fallback of `Inches(-1)`. The conversion requires a nonnegative length, so the result is `Contract`. The copy indexes the array directly and reports `Bounds`.

The [storage rules](../../../../Experiments/GenericScopeChecks/README.md) let an editable caller store imported concrete records in private arrays. This program uses the retained package runner. Keep the public entry scalar.

## Share the growing inventory

Now give [Counter](../reuse/Counter.gv) access to the new cut. It already calls `Desk.Lookup`, which calls `Stock.Cut`. You can change the storage without changing either caller.

Keep the module options from the first block. Start from an unedited copy.

```sh
p=$(mktemp -d)
cp "$app" "$app.json" "$i/reuse/Counter.gv" "$i/reuse/Counter.gv.json" "$i/reuse/Counter.gv.tests.json" "$p/"
printf '%s\n' "$p/Stock.gv"
```

In this copy of `Stock.gv`, change `public int main(int slot)` to `public int Cut(int slot)` and save. Pack the two libraries with their exact imports.

```sh
./give pack "$@" Stock "$p/Stock.gv" > "$p/stock.json"
stock=$(shasum -a 256 "$p/stock.json" | cut -d' ' -f1)
set -- "$@" --module "$p/stock.json" "$stock"
./give pack "$@" Desk "$i/reuse/Desk.gv" > "$p/desk.json"
desk=$(shasum -a 256 "$p/desk.json" | cut -d' ' -f1)
set -- --package --entry Counter.main "$@" --module "$p/desk.json" "$desk"
printf '8\n' | ./give run "$@" "$p/Counter.gv" -
./give test "$@" "$p/Counter.gv"
```

The run returns `"3302"`. The test should fail at **case 5**. Its expectation came from a rack with only eight cuts. In your copy of `Counter.gv.tests.json`, replace `{"input":"8","failure":"Contract"}` with `{"input":"8","value":"3302"}` and save.

```sh
./give test "$@" "$p/Counter.gv"
```

All six cases should pass. Slot 4 still overflows. Both packed libraries use [experimental v38](../../../../Experiments/LanguageChecks/Modules.md#imported-record-elements). The same `Desk.gv` built against the [original rack](../reuse/README.md) uses v37. Repack dependents when changing which library they use.

Continue with [bin numbers](../bins/README.md) to distinguish a stored zero from a missing cut.
