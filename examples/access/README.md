# A checkout in two packages

A shop takes ten percent off the original price and adds five percent of the original price as tax. Both calculations round down to whole cents. A tag for 100 cents costs 95. A negative price fails the tag's validator.

## Build from source

[Tags.gv](Tags.gv) gives a tag a private calculation called `Tenths`. The tag can call it from `Saving`. [Rates.gv](Rates.gv) supplies `Tax` and the public `Quote`. [Checkout.gv](Checkout.gv) imports `Prices` and uses both internal operations to calculate the total directly.

Run from the checkout root.

```sh
d=examples/access
mkdir -p tmp
out=$(mktemp -d tmp/checkout.XXXXXXXX)
./give package --entry Shop.main "$d/Tags.gv" "$d/Rates.gv" "$d/Checkout.gv" > "$out/shop.json"
printf '%s\n' '{"id":"sale","entry":"Shop.main","args":["100"]}' \
  '{"id":"bad","entry":"Shop.main","args":["-1"]}' \
  '{"id":"hidden","entry":"Prices.Tax","args":["100"]}' |
  ./give serve "$out/shop.json"
```

Expect a value of `"95"`, a `Contract` failure and an `InvalidRequest`. The package retains the price validator and private calculations that the entry needs. Only `Shop.main` accepts requests. Omitting `--entry` also exposes the eligible public application function `Prices.Quote`. Neither form exposes `Tax`.

## Pin the library

Build the same two source files into one closed library. [Client.gv](Client.gv) uses the price quote that the library advertises. The `*.build.gv.json` files name the original sources for the pack and link commands. They keep the same files available to the editor as open package units.

```sh
./give pack Prices "$d/Tags.build.gv.json" "$d/Rates.build.gv.json" > "$out/prices.json"
pin=$(python3 -c 'import hashlib,sys; print(hashlib.sha256(open(sys.argv[1],"rb").read()).hexdigest())' "$out/prices.json")
./give link "$out/prices.json" "$pin" "$d/Client.build.gv.json" > "$out/client.json"
printf 100 | ./give run-plan "$out/client.json" -
./give package --module "$out/prices.json" "$pin" "$d/Client.gv" > "$out/service.json"
printf '%s\n' '{"id":"sale","entry":"Shop.main","args":["100"]}' | ./give serve "$out/service.json"
```

Both paths return `"95"`. Replace `Client.gv` with `Checkout.gv` in the last package build. It fails because `Saving` and `Tax` belong to the library's compilation. A caller cannot extend the sealed namespace. Repacking after changing even a private body needs a new pin. A pin identifies exact bytes. Source modules contain the source, including private code.

## Edit the package

In the Give editor, open **Tags.gv**, **Rates.gv** and **Checkout.gv** in Auto. Choose **Give: Bind Open Package** and select those three tabs. Leave **Client.gv** out of this selection because it supplies a second `Shop.main`.

- After `tag.` in Checkout, completion includes `Saving`, `Sale`, `Original` and `cents`. Go to the definition of `Saving` to reach Tags. Inside `Saving`, completion after `self.` also includes `Tenths`.
- Change `internal operation Credit Saving` to `private operation Credit Saving`. The call from Checkout becomes inaccessible. Undo the change to restore navigation.
- Try `public operation Credit Saving`. The public signature would expose the internal type `Credit`, so the compiler reports `GV4011`.
- Move `Nonnegative` into Rates. Both files declare `Prices`. The private validator remains available to the tag.

[Source and module checks](../../Experiments/ExpressionChecks/AccessChecks.cs), [CLI and model checks](../../Experiments/LanguageBreadth/access.py) and [editor checks](../../Experiments/Editor/tests/access.cjs) exercise these boundaries.
