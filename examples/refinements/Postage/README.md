# A private postage policy

[Rates.gv](Rates.gv) exports one function, `Quote(grams, express)`. The [shop](Upgrade.gv) computes the difference between two quotes in cents. Changing the carrier policy requires a new module pin. The shop never needs the carrier’s private types.

Run these commands from the checkout root. Save the output of `pack` as written so the digest covers the exact module bytes.

```sh
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/postage.XXXXXXXX")
example=examples/refinements/Postage
./give pack Postage "$example/Rates.gv" > "$work/rates.json"
pin=$(shasum -a 256 "$work/rates.json" | cut -d ' ' -f1)
./give link "$work/rates.json" "$pin" "$example/Upgrade.gv" > "$work/upgrade.json"
printf 350 | ./give run-plan "$work/upgrade.json" -
./give package --entry Shop.main --module "$work/rates.json" "$pin" "$example/Upgrade.gv" > "$work/shop.json"
printf '%s\n' '{"id":"p","entry":"Shop.main","args":["350"]}' '{"id":"q","entry":"Shop.main","args":["0"]}' |
    ./give serve "$work/shop.json" --workers 1
./give model owned "$work/shop.json" "$work/shop.gasm"
```

The scalar command prints `"155"`. A 350 gram parcel uses four 100 gram blocks. Standard delivery costs 160 cents. Express delivery costs 240 cents plus 75 cents for handling. The first service request returns the same difference. The second reports `Contract` because the weight must be positive.

## How the calls bind

- `Parcel` has the field required by `Weighed`. This structural match makes `parcel.Blocks()` available. The `Positive` validator guards the projection.
- `Standard` and `Express` declare that they implement `Rate`. Standard uses the default price. Express overrides it. Both implementations must accept a positive number of blocks and return a positive price.
- Rebinding `rate` changes which implementation runs. In `shop.gasm`, inspect `Postage.Price` and the selector carried by `Postage.Rate`. Only the selected implementation contributes a result. A client cannot construct the private contract or supply a selector.

The [round-trip checks](../../../Experiments/ExpressionChecks/private_contracts.py) compare direct source and sealed packages byte for byte, replay the listing and compact encoding, and exercise both execution modes. The [project inventory](../../../Experiments/NumericHost/README.md#check-the-repository-projects) checks the same linked scalar plan on each numeric target.
