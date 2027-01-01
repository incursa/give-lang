# Store lengths in a page

Suppose a rack has eight numbered slots. A lookup takes the slot number and returns the cut length in **tenths of a millimetre**. Slot 0 holds twelve inches, so its answer is `3048`. Slot 1 holds a real zero. A slot outside 0 through 7 gives a contract failure.

This checkout example uses .NET 10. The isolated [Units Lab](../../learn/Units.md) handles one library. This example combines two, so use a terminal at the root of a checkout with the experimental v19 reader.

## Read the caller

[Length.gv](Length.gv) is the conversion library from the units lesson. [Page.gv](../Page.gv) already knows how to store eight values of one type. [Stock.gv](Stock.gv) imports both libraries and keeps the inventory private.

```give
namespace Stock;

import Give.Collections;
import Length;

private const Page<Inches> Cuts = Page<Inches>(
    Inches(12), Inches(0), Inches(10), Inches(8454660),
    Inches(8454661), Inches(3), Inches(7), Inches(18));

public int main(int n) {
    return ToTenths(At(Cuts, n, Inches(-1)));
}
```

`Page<Inches>` keeps the unit on each value. In `At`, the page and fallback agree on `Inches`, so the compiler can infer the argument. A hit skips the fallback. A miss selects `Inches(-1)`, which fails the nonnegative precondition in `ToTenths`. Multiplication happens only for the selected cut.

## Run the saved cases

Run these commands in one shell. Each pin is the SHA-256 of one exact library file produced by `give pack`. The `set` command below saves the common options in the shell's positional parameters. `"$@"` passes those options to each command.

```sh
d=$(mktemp -d)
i=examples/collections/inventory
./give pack Length "$i/Length.gv" > "$d/length.json"
./give pack Give.Collections examples/collections/Page.gv > "$d/page.json"
length=$(shasum -a 256 "$d/length.json" | cut -d' ' -f1)
page=$(shasum -a 256 "$d/page.json" | cut -d' ' -f1)
set -- --package --entry Stock.main --module "$d/length.json" "$length" --module "$d/page.json" "$page"
./give test "$@" "$i/Stock.gv"
printf '0\n' | ./give run "$@" "$i/Stock.gv" -
```

Expect `PASS Stock.main · 11 cases, checked and prepared` followed by `"3048"`. The [saved expectations](Stock.gv.tests.json) also check one more lookup after errors.

| Slot | Cut in inches | Outcome |
| ---: | ---: | --- |
| 0 | 12 | 3048 |
| 1 | 0 | 0 |
| 3 | 8454660 | 2147483640 |
| 4 | 8454661 | Overflow |
| 7 | 18 | 4572 |
| 8 | missing | Contract |

## Replace a cut

Work on a copy. Keep both library files and the shell options from above.

```sh
cp "$i/Stock.gv" "$i/Stock.gv.json" "$i/Stock.gv.tests.json" "$d/"
printf '%s\n' "$d/Stock.gv"
```

Open the printed path in your editor. Replace the return statement with these two lines and save.

```give
    var repaired = With(Cuts, 4, Inches(12));
    return ToTenths(At(repaired, n, Inches(-1)));
```

```sh
printf '4\n' | ./give run "$@" "$d/Stock.gv" -
./give test "$@" "$d/Stock.gv"
```

The answer is now `"3048"`. The old fifth case should fail. In the copy of `Stock.gv.tests.json`, replace `{"input":"4","failure":"Overflow"}` with `{"input":"4","value":"3048"}`. Save and rerun the test.

```sh
./give test "$@" "$d/Stock.gv"
./give test "$@" "$i/Stock.gv"
```

Both sets should pass. `With` returns a new page, and looking at the original `Cuts` still finds the longer piece. Try replacing `Inches(12)` in the new line with `Millimetres(12)`. Both types store an integer, but the page requires `Inches`. The compiler rejects the mix before execution.

## What travels in the package

The two library pins are unchanged. The [retained package](../../../Experiments/Computation/ApplicationBoundaries.md#private-fields-in-giveentriesv19) records that `Stock` stores the page and `Length` defines the element. Older readers refuse this package. Storing plain integers and constructing an `Inches` at the conversion call would have a different type boundary and can still use the older format.

Keep `main` in the application and the exported result scalar. To reuse the lookup, [move it into a library](reuse/README.md) and pin that library from another one. To grow the rack, [append a ninth cut](grow/README.md) with the Series library. Scalar linking, HTTP publishing and host operations stay outside this route. See the [private storage rules](../../../Experiments/GenericScopeChecks/README.md).
