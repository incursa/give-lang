# Ask the supplier only for a missing bin

Bin 2 is missing from the [seven-bin rack](../README.md#index-a-seven-bin-rack).
The [supplier table](Desk.gv.reads.json) offers five inches for it. After
a delivery the rack has a cut of **zero inches** in bin 2. Does the desk
still ask the supplier?

The [desk](Desk.gv) passes `Supplier(number)` as the spare argument to
[WithDelivery](../frozen/Stock.gv). The stock library stores `Inches`
and looks up a validated bin number. Give evaluates the spare only if
the lookup needs it. The desk owns the read. All four libraries stay pure.

## Pack the libraries and review the read

Use one terminal at the root of the development checkout with .NET 10.
These commands put the editable files and module copies in a fresh
folder under `tmp`. This is a local table exercise. No network is involved.

```sh
i=examples/collections/inventory
b="$i/bins"
mkdir -p tmp
d=$(mktemp -d "$PWD/tmp/Supply desk.XXXXXXXX")
cp "$b"/supply/Desk.gv* "$d/"
printf 'Edit the copies in %s\n' "$d"
supply_pin() {
    shasum -a 256 "$1" | cut -d' ' -f1
}
./give pack FrozenCollections examples/collections/FrozenDictionary.gv > "$d/map.json"
./give pack Length "$i/Length.gv" > "$d/length.json"
./give pack Locations "$b/Locations.gv" > "$d/bins.json"
set -- --module "$d/map.json" "$(supply_pin "$d/map.json")" \
       --module "$d/length.json" "$(supply_pin "$d/length.json")" \
       --module "$d/bins.json" "$(supply_pin "$d/bins.json")"
./give pack "$@" Stock "$b/frozen/Stock.gv" > "$d/stock.json"
set -- --package --entry Desk.main "$@" --module "$d/stock.json" "$(supply_pin "$d/stock.json")" \
       --table "$d/Desk.gv.reads.json"
./give inspect "$@" "$d/Desk.gv" > "$d/Desk.gv.binding.json"
cat "$d/Desk.gv.binding.json"
```

Check the caller, four module digests and table against the files in
that folder. The entry is `Desk.main`. The only operation is a read of
`host.Desk.Supplier(int) → int` from `Give.Local.Table`. The package
digest starts with `695f0aae`. If you approve this binding, check
`grantSha256` against the value below before running the commands.

```sh
grant=cc75020812e392e57f8090deee33aa75b0f9d6502ccb5042d82b4474e146e63d
./give test "$@" --allow-read "$grant" "$d/Desk.gv"
printf '2\n' | ./give run "$@" --allow-read "$grant" "$d/Desk.gv" -
```

The ten [saved cases](Desk.gv.tests.json) pass in checked and prepared
execution. Bin 2 returns `"1270"`, five inches in tenths of a millimetre.
Try another number in the last command.

| Bin | Outcome | Supplier calls |
| --- | --- | --- |
| 1 | A zero already on the rack gives `"0"` | 0 |
| 2 | Five inches give `"1270"` | 1 |
| 4 | A negative reply fails `Contract` | 1 |
| 5 | The local table has no answer | 1 |
| 8 | A zero supplied by the table gives `"0"` | 1 |
| 12 | A conversion on the rack fails `Overflow` | 0 |
| 1000 | The bin number fails `Contract` | 0 |

Permission covers a **possible** read. You must approve the binding
before running even bin 1. A missing table row is a host error and
cannot satisfy a saved case expecting a Give failure.

## Receive a zero-length cut

In the copy of `Desk.gv` change only `var arrived = false;` to
`var arrived = true;` and save. Leave the modules, table and cases alone.
Try the old approval first. This command should fail before evaluation.

```sh
printf '2\n' | ./give run "$@" --allow-read "$grant" "$d/Desk.gv" -
```

Inspect again. The new package digest starts with `c98503d8`. The read
is still possible for other bins.

```sh
./give inspect "$@" "$d/Desk.gv" > "$d/Desk.gv.binding.json"
cat "$d/Desk.gv.binding.json"
```

If you approve the revised binding, verify its new digest, then run bin 2
and the old expectations.

```sh
grant=77d8eefc36b94f66ca4fb208c25cbc9fba75e25ce2590f051e24f2bd62515ceb
printf '2\n' | ./give run "$@" --allow-read "$grant" "$d/Desk.gv" -
./give test "$@" --allow-read "$grant" "$d/Desk.gv"
```

Bin 2 returns `"0"` with **zero supplier calls**. Case 2 still expects
`1270`, so it fails. Change only that case to `{"input":"2","value":"0"}`
in the copy of `Desk.gv.tests.json`. The expectations do not authorize
a read, so you can reuse the approval for the revised desk.

```sh
./give test "$@" --allow-read "$grant" "$d/Desk.gv"
```

All ten cases pass again. The [execution checks](../../../../../Experiments/GenericForeachChecks/InventoryChecks.Supplier.cs)
count actual callbacks, including when an answer is held. For the local
table format see [Library Desk](../../../../../Experiments/LibraryDesk/README.md).

Next, [quote two bins in one order](order/README.md). Use the same four
pins and table to compare independent reads with two serial assignments.

## Inspect both zeroes in VS Code

For this part use a matching [development editor](../../../../../Experiments/Editor/README.md#build-the-development-extension)
in a trusted local checkout. The original 0.14.40 extension and the
single-library Units Lab predate this example. Use the files in the `$d`
folder from the terminal steps. Start before the delivery edit to see the
original miss, or use the final approval to compare the two zeroes directly.

1. Open the saved copy of `Desk.gv` in Auto mode. Choose **Give: Bind
   Library Consumer**, then **Add pinned modules**. Select `map.json`,
   `length.json`, `bins.json` and `stock.json` from the same folder.
   Enter the expected SHA-256 for each from the reviewed
   `Desk.gv.binding.json`. The module names in that order are
   `FrozenCollections`, `Length`, `Locations` and `Stock`. Leave record
   entries blank and select only the copy of `Desk.gv`.
2. Use Go to Definition on `WithDelivery` to open the pinned stock source.
   Return to the desk and choose **Give: Debug Local Request**. Enter
   `2`. Check the input, read and displayed digest. Choose **Start one
   read-only request** if you agree. Each launch asks separately.
3. Before delivery, **Providers** shows `Supplier` waiting at `Desk.gv 9:42`.
   The editor moves to `Supplier(number)`. Choose **Give: Resolve Local
   Request…** for `1270` in **Request**. Step Back twice to the earlier
   wait. Its location now says `unmapped`. Continue shows the answer
   again without another lookup.
   Stop the session. Start another and try **Give: Cancel Local Request**
   followed by **Give: Finish Local Cleanup**. There is no result.
4. To try an edit while waiting, launch bin 2 again. Save the delivery
   change. The old request can no longer resolve. Cancel, finish cleanup and stop it.
   Run the second inspection in the terminal, review the new digest and
   bind the saved desk again with the same pins.
5. After delivery, bin 2 finishes with `0` and no provider. Stop it and
   request bin 8. It waits for `Supplier`. Resolve it to get `0` from
   the table. Bin 12 still fails with `Overflow` without a lookup.

The debugger can point to a direct call or a [call to a local helper](order/README.md#switch-between-the-two-pending-calls)
in the saved caller. Resolving, canceling or editing withdraws the
locations. A read inside a pinned library stays `unmapped`. Go to
Definition still opens the library source from the pin. This exercise uses
an in-memory table and starts no HTTP server.
