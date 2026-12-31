# Share the stock lookup between applications

[Counter.gv](Counter.gv) imports one library, `Desk`. It asks for the length of the cut in a slot. [Desk.gv](Desk.gv) calls `Stock.Cut`. Only [Stock.gv](Stock.gv) knows about the [page](../../Page.gv) and the [unit](../Length.gv). After this exercise, [add a ninth cut](../grow/README.md) without changing either caller.

```give
namespace Counter;

import Desk;

public int main(int slot) {
    return Lookup(slot);
}
```

The answer is an integer in tenths of a millimetre. If you want to see how the lookup works first, [start with the single application](../README.md). This version moves the lookup from `main` to the public function `Cut`. The stored lengths remain private.

## Run it

Use .NET 10 and the development checkout. Stay at the checkout root in the same terminal for all the steps. The isolated VS Code kit supports a single library. This exercise uses four.

Make a copy you can edit, and keep the two original dependencies in `"$@"`. A pin identifies the exact bytes of a packed module.

```sh
i=examples/collections/inventory
d=$(mktemp -d)
cp "$i"/reuse/*.gv* "$d/"
printf 'Edit the copies in %s\n' "$d"
inventory_pin() {
    shasum -a 256 "$1" | cut -d' ' -f1
}
./give pack Length "$i/Length.gv" > "$d/length.json"
./give pack Give.Collections examples/collections/Page.gv > "$d/page.json"
set -- --module "$d/length.json" "$(inventory_pin "$d/length.json")" --module "$d/page.json" "$(inventory_pin "$d/page.json")"
```

Pack the lookup and its forwarder, then run the six [saved cases](Counter.gv.tests.json). The shell function below supplies the two original dependencies and the chosen pair of revisions.

```sh
./give pack "$@" Stock "$d/Stock.gv" > "$d/stock1.json"
./give pack "$@" --module "$d/stock1.json" "$(inventory_pin "$d/stock1.json")" Desk "$d/Desk.gv" > "$d/desk1.json"
inventory_cases() {
    ./give test --package --entry Counter.main \
        --module "$d/length.json" "$(inventory_pin "$d/length.json")" \
        --module "$d/page.json" "$(inventory_pin "$d/page.json")" \
        --module "$1" "$(inventory_pin "$1")" \
        --module "$2" "$(inventory_pin "$2")" "$d/Counter.gv"
}
inventory_cases "$d/stock1.json" "$d/desk1.json"
```

Expect `PASS Counter.main · 6 cases, checked and prepared`. The first case passes because it expects `Overflow`. Slot 4 holds 8,454,661 inches. Multiplying by 254 exceeds the maximum signed 32-bit result. The following case still converts 12 inches to `3048`.

## Change the inventory

In your copy of `Stock.gv`, change `Inches(8454661)` to `Inches(12)` and save. Keep `Desk.gv`, `Counter.gv` and the tests unchanged.

```sh
./give pack "$@" Stock "$d/Stock.gv" > "$d/stock2.json"
inventory_cases "$d/stock2.json" "$d/desk1.json"
```

Expect `Stale pin for module 'Stock' imported by 'Desk'`. The command supplied the correct digest of each file. The first `Desk` still names the old `Stock`, so the compiler stops before executing any case. Rebuild only `Desk` against the new pin.

```sh
./give pack "$@" --module "$d/stock2.json" "$(inventory_pin "$d/stock2.json")" Desk "$d/Desk.gv" > "$d/desk2.json"
printf '4\n' | ./give run --package --entry Counter.main "$@" \
    --module "$d/stock2.json" "$(inventory_pin "$d/stock2.json")" \
    --module "$d/desk2.json" "$(inventory_pin "$d/desk2.json")" "$d/Counter.gv" -
inventory_cases "$d/stock1.json" "$d/desk1.json"
```

The revised lookup returns `"3048"`. The last command uses the original files, so case 1 still sees `Overflow` and all six cases pass. Try `inventory_cases "$d/stock2.json" "$d/desk2.json"` to see the outdated expectation fail in case 1. For the revised pair, change only `{"input":"4","failure":"Overflow"}` to `{"input":"4","value":"3048"}` in your copy of `Counter.gv.tests.json` and run that command again.

## What the caller can see

Supplying a module file verifies a dependency. Only an explicit import makes its public names available. `Counter` cannot call `Cut`, construct `Inches`, use `At` or inspect `Cuts` through `Desk`. Each library names its direct dependencies, even though the command supplies the full set.

This is an experimental [source module format](../../../../Experiments/LanguageChecks/Modules.md#imported-record-elements). `Stock` and `Desk` use `give.module.v37` and keep their exports pure and scalar. A separate [editable desk](../bins/supply/README.md) can supply a read to a pure library in a retained package. `Length` and `Give.Collections` keep their original formats. The example runs in the local package host. Single-plan linking and HTTP publication remain outside this route.
