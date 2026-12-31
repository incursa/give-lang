# Ask a partner only when the museum has no price

Exhibit 10 is free. Exhibit 12 costs 900 cents. Both prices live in a
private frozen dictionary in [Tickets.gv](Tickets.gv). For other exhibits
the museum asks a partner.

```give
var price = FrozenGetOr(Prices, exhibit, PartnerPrice(exhibit));
return Require(price >= 0, price);
```

The declaration `read int PartnerPrice(int exhibit);` tells Give the
fallback has type `int`. The compiler can check the generic call without
running a lookup. At execution time a stored zero is a hit. An exhibit
that fails the input contract never reaches either lookup.

## Run the counter

Start from the checkout root with .NET 10 on PATH. Use a fresh directory.
The [counter](Counter.gv) imports the museum. The museum imports
[the collection library](../../../examples/collections/FrozenDictionary.gv).
Supply both exact modules when building the counter.

```sh
mkdir -p tmp
dir=$(mktemp -d "$PWD/tmp/museum.XXXXXXXX")
cp Experiments/LibraryDesk/Museum/*.gv* "$dir/"
cp Experiments/LibraryDesk/Museum/prices.json "$dir/"
frozen=7e35305643651bb2866c882514867f4cfec04ff078ba6cdec4d53f1c78a3ca59
tickets=c0075e4ecdcad44bcce914267d61f829b60c7d16c5889a37c5f2decfc2303297
./give pack FrozenCollections examples/collections/FrozenDictionary.gv > "$dir/frozen.json"
./give pack --module "$dir/frozen.json" "$frozen" Museum.Tickets "$dir/Tickets.gv" > "$dir/tickets.json"
set -- --package --entry Museum.Counter.Quote \
    --module "$dir/tickets.json" "$tickets" --module "$dir/frozen.json" "$frozen" \
    --table "$dir/prices.json"
./give inspect "$@" "$dir/Counter.gv"
```

Review the source, [table](prices.json), both pins and the named read
`host.Museum.Tickets.PartnerPrice`. The local runner needs permission
for this read before it sees an input. The grant below applies to these
exact bytes. If you approve them, run the following in the same shell.

```sh
grant=78e0399c73488e79cc25e6578ae6409f493ac2555bdb450760cbf4f84f2780c2
./give test "$@" --allow-read "$grant" "$dir/Counter.gv"
printf '11\n' | ./give run "$@" --allow-read "$grant" "$dir/Counter.gv" -
```

The [six saved cases](Counter.gv.tests.json) run in checked and prepared
mode. The single request returns `"450"`. Try changing the exhibit number.

| Exhibit | Partner response | Counter outcome |
| --- | --- | --- |
| 10 | Skipped | 0 |
| 12 | Skipped | 900 |
| 11 | 450 | 450 |
| 13 | 0 | 0 |
| 14 | −1 | Give contract failure |
| 0 | Skipped | Give contract failure |
| 15 | Missing row | Local provider error |

The table deliberately omits 10 and 12. If either local price caused a
partner lookup, the corresponding saved case would fail. To change the
price of exhibit 12, edit `Tickets.gv`, repack it, update the pin and
review the new application before accepting a fresh grant. The saved
expectation still checks 900 until you change it.

Run `sh Experiments/LibraryDesk/verify.sh` for the [comparison checks](check.py).
They also exercise explicit type arguments, a named fallback, a separate
catalog and an edited price. The [Bookshop walkthrough](../README.md)
covers the local debugger and the binding review.
