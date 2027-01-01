# Group parcels by dock

The loading dock gets parcels in arrival order. A dock can get any number
of parcels up to the collection limits. Keep the order in which the docks
first appeared, and the order of the tags within each dock.

* [Receiving](Receiving.gv) takes an `Arrival[]` and returns a `Shipment[]`.
  A shipment has a dock name and its own `ulong[]` of tags.
* [Gate](Gate.gv) returns the first dock with more than one arrival,
  along with its final tag. A valid tag can be zero. The two possible
  answers are `Review.NoRepeat()` and `Review.Repeat(dock, tag)`.
* [Dispatch](Dispatch.gv) calls Gate and handles both answers. Its sample
  gets west, east, east, west. East gets two deliveries first, but the
  first dock in arrival order is west.

## Run the two stages

From the checkout root with the .NET 10 SDK, create a temporary directory
and pin the text index. Run the saved examples in both execution modes.

```sh
rows=examples/collections/receiving
work=$(mktemp -d)
./give pack Indexes examples/collections/IndexedDictionary.gv > "$work/index.json"
index=$(shasum -a 256 "$work/index.json" | cut -d' ' -f1)
./give test --component Receiving.GroupByDock --module "$work/index.json" "$index" "$rows/Receiving.gv"
./give pack --module "$work/index.json" "$index" Receiving "$rows/Receiving.gv" > "$work/receiving.json"
receiving=$(shasum -a 256 "$work/receiving.json" | cut -d' ' -f1)
./give test --component Gate.LastRepeat --module "$work/index.json" "$index" --module "$work/receiving.json" "$receiving" "$rows/Gate.gv"
```

Give a second west parcel tag zero. The terminal reads numbers as
quoted decimals so all 64 bits survive a JSON round trip.

```sh
cat > "$work/arrivals.json" <<'JSON'
[
  {"type":"Receiving.Arrival","fields":{"dock":"west","tag":"7"}},
  {"type":"Receiving.Arrival","fields":{"dock":"east","tag":"4"}},
  {"type":"Receiving.Arrival","fields":{"dock":"west","tag":"0"}}
]
JSON
./give run --component Receiving.GroupByDock --module "$work/index.json" "$index" "$rows/Receiving.gv" - < "$work/arrivals.json"
./give run --component Gate.LastRepeat --module "$work/index.json" "$index" --module "$work/receiving.json" "$receiving" "$rows/Gate.gv" - < "$work/arrivals.json"
```

The first command shows west with tags 7 and 0, then east with tag 4.
The second starts with the original arrivals. Gate calls Receiving directly
and inspects the typed rows. JSON is used only at the terminal.

```json
{"type":"Gate.Review","case":"Repeat","fields":{"dock":"west","tag":"0"}}
```

Remove the final west arrival and its preceding comma in the input file
and rerun the last command. The answer changes to `NoRepeat` with empty
fields. See all ten [input groups](Receiving.gv.tests.json) and
[expected answers](Gate.gv.tests.json).

## Follow one update

The private dictionary holds a `Load` for each dock. Look up the dock
once. On a miss, start with an empty list of tags.

```give
var found = OpenName(index, item.dock);
var earlier = EntryOr(found, Load(ulong[]()));
index = SetEntry(found, Load(Append(earlier.tags, item.tag)));
```

`found` keeps the key and the dictionary it came from. `SetEntry` adds
a new dock or preserves the position of an existing dock.
The old dictionary and the old tag list keep their previous values.
Using the same `found` twice gives two independent versions. Open a new
entry on the latest dictionary to include intervening arrivals.

## Keep the whole pipeline in Give

Seal Gate, then run Dispatch against the exact three libraries. Try a tag
above the range of consecutive integers a JavaScript number can represent.

```sh
./give pack --module "$work/index.json" "$index" --module "$work/receiving.json" "$receiving" Gate "$rows/Gate.gv" > "$work/gate.json"
gate=$(shasum -a 256 "$work/gate.json" | cut -d' ' -f1)
printf '"9007199254740993"\n' | ./give run --component Dispatch.main --module "$work/index.json" "$index" --module "$work/receiving.json" "$receiving" --module "$work/gate.json" "$gate" "$rows/Dispatch.gv" -
```

Expect `"9007199254740993"`. Only the scalar argument and result cross
the process boundary. The immutable dictionary and its private `Load` type
stay in Receiving. The public [component interface](../../../Experiments/ArrayChecks/Components.md)
also accepts typed values from .NET.

This exercise uses the development checkout. Earlier kits cannot open
a module that requires private nested collections.
