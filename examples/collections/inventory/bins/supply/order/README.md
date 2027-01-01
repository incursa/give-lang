# Quote two bins

An order needs one cut from the bin you select and one from bin 8.
The [supplier](../Desk.gv.reads.json) offers five inches for bin 2 and
zero for bin 8. A total of `1270` tenths of a millimetre tells you the
length. Can you tell from that number how many reads happened?

[Order.gv](Order.gv) keeps the lookup inside an ordinary function.
Each call to `Quote` asks the supplier only for a missing bin.

```give
private int Quote(int number) {
    return WithDelivery(number, false, Supplier(number));
}

public int main(int number) {
    var first = Quote(number);
    var second = Quote(8);
    return first + second;
}
```

## Run the order

In a terminal at the development checkout root, run the first command
block of [Pack the libraries and review the read](../README.md#pack-the-libraries-and-review-the-read).
Keep that terminal open. The following commands reuse its four modules
and table in `$d`. Edit only the copy of `Order.gv` in that folder.
It is a separate caller with the same entry name, `Desk.main`.

```sh
cp "$b"/supply/order/Order.gv* "$d/"
cp "$d/Desk.gv.reads.json" "$d/Order.gv.reads.json"
set -- --package --entry Desk.main \
       --module "$d/map.json" "$(supply_pin "$d/map.json")" \
       --module "$d/length.json" "$(supply_pin "$d/length.json")" \
       --module "$d/bins.json" "$(supply_pin "$d/bins.json")" \
       --module "$d/stock.json" "$(supply_pin "$d/stock.json")" \
       --table "$d/Order.gv.reads.json"
./give inspect "$@" "$d/Order.gv" > "$d/Order.gv.binding.json"
cat "$d/Order.gv.binding.json"
```

Review the files, the four module digests and the single read
`host.Desk.Supplier(int) → int` on `Give.Local.Table`. The same
permission covers both calls. If you agree and `grantSha256` matches,
run the [eight cases](Order.gv.tests.json) and try bin 2.

```sh
grant=5ac1ed82febcb0534e96d35e62521389a298bc0cbcc4730c432552234611cc9d
./give test "$@" --allow-read "$grant" "$d/Order.gv"
printf '2\n' | ./give run "$@" --allow-read "$grant" "$d/Order.gv" -
```

You should see eight passing cases and `"1270"`. Bin 8 as input quotes
that same bin twice. Its two zeroes add to zero.

## Switch between the two pending calls

Use a trusted checkout and the [matching development extension](../../../../../../Experiments/Editor/README.md#build-the-development-extension).
The installed 0.14.40 extension and the single-library Units Lab predate this command.
Start with the original `Order.gv` and the files you just reviewed.

1. Open the saved `Order.gv` in Auto mode. Choose **Give: Bind Library
   Consumer** and **Add pinned modules**. Choose `map.json`, `length.json`,
   `bins.json` and `stock.json`. Enter the corresponding digests from
   `Order.gv.binding.json`. Leave record entries blank and select only `Order.gv`.
2. Choose **Give: Debug Local Request**, enter `2`, check the displayed
   binding and choose **Start one read-only request**. Expand **Providers**
   in Variables. Both lookups are waiting.
3. Run **Give: Switch Pending Lookup…** and pick `#2`. VS Code selects
   the second lookup's frame and moves the caret to `Quote(8)` on line 13.
   Run the command again and choose `#1` for `Quote(number)` on line 12.
   Both rows show `Supplier call inside Quote at Order.gv 8:40`. That
   expression is shared. Each lookup has one frame.
4. Switching leaves both reads on hold. Choose **Give: Resolve Local
   Request…** once for the whole order. Look for `1270` in **Request**.
   Step Back three times to inspect the earlier waits. They now say
   `unmapped`. Stop the session.

Try changing `first + second` to `second + first`. Save, inspect again,
review the new digest and bind again. The occurrence numbers follow
demand order, so `#1` now leads to line 13. Restore the original before
continuing below. If you edit while waiting, cancel the old request,
choose **Give: Finish Local Cleanup** and stop before restarting.

## Wait for the first quote

In `Order.gv`, replace `public int main` with `public serial int main`.
Save. The previous approval now fails. Review the new build.

```sh
./give inspect "$@" "$d/Order.gv" > "$d/Order.gv.binding.json"
cat "$d/Order.gv.binding.json"
```

Check that only your intended changes are present. If you approve this
binding, compare the new digest and rerun.

```sh
grant=b926f791bf7c3a17e49a83029c5019c3f6bdae7dfa050f8f515a4ce1239ebf26
./give test "$@" --allow-read "$grant" "$d/Order.gv"
printf '2\n' | ./give run "$@" --allow-read "$grant" "$d/Order.gv" -
```

The answers stay the same. The two assignments now run in order.
The [local host checks](../../../../../../Experiments/LibraryDesk/supplier.py)
hold the first reads before returning any answers.

| Input | Ordinary assignments | Separate serial assignments |
| --- | --- | --- |
| 2 | Bins 2 and 8 can wait together. | Bin 8 starts after bin 2 succeeds. |
| 1 | Only bin 8 waits. Bin 1 is stocked. | Only bin 8 waits. |
| 4 | Both can start. A negative reply for bin 4 fails its contract. | The first quote fails and bin 8 never starts. |
| 12 | Bin 8 can wait even though the stocked cut overflows. | The conversion fails before any read. |

Two calls in a **single** statement, such as
`return Quote(number) + Quote(8);`, can still overlap in a serial
function. Keep the supplier argument inside `Quote`. Writing
`WithDelivery(number, false, Supplier(number))` directly in a
[serial assignment](../../../../../../Experiments/LanguageChecks/Modules.md#serial-call-compatibility)
requires the caller to finish the supplier expression too. That version
asks for bin 1, which has no supplier row.

## Share a quote or request another

Restore ordinary `main`. Replace `var second = Quote(8);` with
`var second = first;`. With input 2 one lookup now serves both cuts.
Try `var second = Quote(number);` instead. That asks twice. Inspect
and review each edit separately. Use its new `grantSha256` with
`./give run`. The saved cases describe the original order.

The fixed table gives `"2540"` both ways. The
[independent callback checks](../../../../../../Experiments/GenericForeachChecks/InventoryChecks.Order.cs)
offer five inches on the first read and three on the second. Two calls
then total `2032`. Reuse still gives `2540`. Those checks also release
the callbacks in either order and verify which failure reaches the caller.

## What can run while both quotes wait?

[Count workers and pending reads](../../../../../../Experiments/WorkerChecks/README.md)
holds both offers open and lets the caller total two other shelves. Compare
one worker with two, release the second offer first and see how a canceled
print affects the next ticket.
