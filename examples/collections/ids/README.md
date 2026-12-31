# Keep an unsigned parcel ID intact

Two readers send IDs 9007199254740992 and 9007199254740993. The first
parcel weighs eight grams. The next weighs nine. [Weights.gv](Weights.gv)
keeps the IDs as `ulong` values from the input through the lookup.

```give
var weights = EmptyIndex<ulong,Reading>();
weights = SetWord(weights, 9007199254740992UL, Reading(8));
weights = SetWord(weights, 9007199254740993UL, Reading(9));
return GetWordOr(weights, label, Reading(-1)).grams;
```

## Run the saved cases

Run these commands from the checkout root with the .NET 10 SDK.

```sh
collection=examples/collections
caller="$collection/ids/Weights.gv"
scratch=$(mktemp -d)
./give pack Indexes "$collection/IndexedDictionary.gv" > "$scratch/index.json"
index=$(shasum -a 256 "$scratch/index.json" | cut -d' ' -f1)
./give test --component Weights.main --module "$scratch/index.json" "$index" "$caller"
for label in 9007199254740992 9007199254740993; do
    printf '"%s"\n' "$label" | ./give run --component Weights.main --module "$scratch/index.json" "$index" "$caller" -
done
```

The [ten saved cases](Weights.gv.tests.json) check both execution modes.
The final two replies are `"8"` and `"9"`. The CLI takes each integer as
a quoted decimal so a JSON client can preserve every bit. Inside Give, use
the `UL` suffix on an unsigned 64-bit literal.

## Change one parcel

In a copy, change `Reading(44)` to `Reading(45)` and rerun the tests.
The second case should fail. IDs 0, 2147483647 and 4294967294 share a
routing code. The index compares the complete ID at candidate positions,
so only ID 2147483647 changes. A zero reading stays zero and a missing
parcel returns −1. The maximum ID, 18446744073709551615, is valid.

[Indexes](../IndexedDictionary.gv) is an ordinary Give library.
`WordFind` looks up a position, `SetWord` inserts or updates, and
`ReplaceWord` requires an existing ID. A new dictionary shares the
unchanged data with its previous version. The same templates work with
[validated keys](../inventory/movements/README.md) and
[text keys](../words/README.md) through their respective operations.
See the [API reference](../../../Experiments/DeveloperPreview/Libraries.md#unsigned-64-bit-keys).
