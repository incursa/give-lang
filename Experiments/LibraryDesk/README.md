# Test and debug a library that reads stock

A bookseller wants twelve copies on each shelf. [The library](Shelf.gv)
already knows that shelf 1 has eight. For other shelves it asks
`OnHand` for the count. [The app](Desk.gv) imports the library and calls
`Restock`. A reader can edit either project, supply local data, save
expected outcomes and inspect a pending request in VS Code.

Run `sh Experiments/LibraryDesk/verify.sh` from the checkout root for the
automated checks. The steps below leave a copy for editing. Use a trusted
local checkout, a .NET 10 SDK on PATH and a new folder under `tmp`.
All reads in this example use a table in memory. There is no network
connection, executable plug-in or write operation.

## Pin the library

```sh
mkdir -p tmp
dir=tmp/bookshop
mkdir "$dir"
cp Experiments/LibraryDesk/Desk.gv* "$dir/"
cp Experiments/LibraryDesk/Shelf.gv* "$dir/"
cp Experiments/LibraryDesk/stock.json "$dir/Desk.gv.reads.json"
./give pack Bookshop.Shelf "$dir/Shelf.gv" > "$dir/shelf.json"
shasum -a 256 "$dir/shelf.json"
```

The unchanged library produces this SHA-256 digest.

```text
59bd8767fbea940c276a2b9352463402a829fbd553069a79b9920790692ffa3f
```

Verify the digest against the library you reviewed. This `give.module.v35`
file carries the source and the declaration of `host.Bookshop.Shelf.OnHand`.
The application must still provide a matching read binding. The stock values
and the choice to allow one request live outside the module.

## Review the application and data

```sh
pin=59bd8767fbea940c276a2b9352463402a829fbd553069a79b9920790692ffa3f
set -- --package --entry Bookshop.Desk.Order --module "$dir/shelf.json" "$pin" \
       --table "$dir/Desk.gv.reads.json"
./give inspect "$@" "$dir/Desk.gv" > "$dir/Desk.gv.binding.json"
cat "$dir/Desk.gv.binding.json"
```

Inspect the saved source, sibling project file, module pins, compiled package
and [table](stock.json). Check that the entry is `Bookshop.Desk.Order` and the
only operation is `host.Bookshop.Shelf.OnHand(int) → int` with effect `read`.
The host is `Give.Local.Table`. For this unedited example the package digest
starts with `c195e1f3` and the table approval digest is shown below.

## Test saved cases and run one input

If you accept this binding, pass its exact digest to each command.
Keep the positional arguments from the previous block.

```sh
grant=c2d014ef300ace20fcea2f3cd769a9237a2565690509dbecb772021230476fe8
./give test "$@" --allow-read "$grant" "$dir/Desk.gv"
printf '3\n' | ./give run "$@" --allow-read "$grant" "$dir/Desk.gv" -
```

The [seven saved cases](Desk.gv.tests.json) run under both checked and
prepared execution. A single run returns the JSON string `"7"`. You can
also supply a file containing one signed decimal integer in place of `-`.

| Shelf | Count supplied | Order |
| --- | --- | --- |
| 1 | Local value 8, no lookup | 4 |
| 2 | 12 | 0 |
| 3 | 5 | 7 |
| 4 | 0 | 12 |
| 5 | 18 | 0 |
| 6 | −1 | `Contract` after one lookup |
| 0 | No lookup | `Contract` before a lookup |

Try input 7. The local provider reports a missing row. A missing response
cannot satisfy a case expecting a Give failure. Input 1 succeeds without a
row because the library skips the lookup. Approval is checked before any
input is evaluated, including an input that will skip every read.

## Inspect the pending request

Use the matching Give extension with desktop VS Code in a trusted local
checkout. Keep the project saved in Auto mode.

1. Open `tmp/bookshop/Desk.gv`. Choose **Give: Bind Library Consumer**,
   then **Add pinned modules**. Select `shelf.json` and enter the module
   digest. Leave the list of record entries empty and select only `Desk.gv`.
2. Use Go to Definition on `Restock`. Check the read-only pinned source.
   Return to `Desk.gv` and choose **Give: Debug Local Request**. Enter `3`.
   The next picker defaults to **Cancel**. Check the entry, input, qualified
   read and full approval digest, then choose **Start one read-only request**.
3. In **Providers**, `OnHand` is pending. The lookup is expanded from the
   library and marked **unmapped**. Go to Definition identifies the library
   function. The runtime evidence does not identify an exact call chain.
4. Choose **Give: Resolve Local Request…** to answer this request from the
   reviewed table, including any later demands. **Request** shows `7`.
   Step Back hides the final result. Continue returns to the end of the
   recording without invoking the provider again.
5. Stop that session and try `2`. Choose **Give: Cancel Local Request**,
   then **Give: Finish Local Cleanup**. The first command requests
   cancellation. The second allows the pending provider to settle and the
   request to finish. Stop or detach requests cancellation and cleanup too.
   Losing the host connection leaves completion unconfirmed.
6. Try `1` for an immediate local result, `6` for a Give contract failure and
   `7` for a local provider error. There is no publication scope.

The [supplier desk](../../examples/collections/inventory/bins/supply/README.md#inspect-both-zeroes-in-vs-code)
uses four pure libraries and a read in the editable caller. After delivery
both bins 2 and 8 return zero. Use **Providers** to see which one waits.
While bin 8 waits the editor points to `Supplier(number)` in the saved
caller. Resolving or canceling withdraws the location. Stepping back
through the request history cannot reopen that live call.

In the [two-bin order](../../examples/collections/inventory/bins/supply/order/README.md#switch-between-the-two-pending-calls),
**Give: Switch Pending Lookup…** moves between two calls that share
the same supplier expression. Both stay on hold until you resolve or
cancel the request.

## Change the data

In `Desk.gv.reads.json` change the response to input 2 from 12 to 7.
A held request loses permission to resolve. Cancel and finish cleanup.
Restoring the original bytes does not reopen that session. The previous
CLI approval also fails against the changed table, even though the Give
program is unchanged.

Run the inspection again, review the new digest and bind the saved project
afresh. Shelf 2 now needs five copies. The old expected result of 0 should
fail the saved test. Change that case to `"value": "5"` only after checking
the new answer. Expectations never authorize a read.

## Keep local prices in a library

The [museum counter](Museum/README.md) keeps a private frozen dictionary
and asks its partner for a price only when the key is absent. Its two
pinned modules exercise the same saved cases and local table workflow.

## Order for two shelves

[Batch.gv](Batch.gv) imports the same stock library and submits both
quantities in one ordered save. The [host checks](../OrderedHelperChecks/README.md)
use an in-memory receiver with separate read and write bindings.
Run `sh Experiments/OrderedHelperChecks/run.sh` from the checkout root.
This exercise requires a host that can save an order. The local table
command and debugger grant read access only.

## Use your own project

- Start from one saved `give.project.v3` consumer and an ordinary public
  entry taking and returning `int`. Supply each direct and transitive
  dependency with its own `--module FILE SHA256`. Set the entry by its full
  name. A pure entry can use the CLI without a table or read approval.
- For one required `int → int` read, use the exact qualified provider name
  and 1 to 256 distinct integer keys in a `give.read-table.v1` file. The
  same key may be read repeatedly. Keep the table within 64 KiB. A
  `give.tests.v1` file has 1 to 256 cases, with signed decimal `input` and
  either `value` or a named `failure`. The case file limit is 1 MiB.
- For the editor, put the pinned modules, `SOURCE.gv.json`,
  `SOURCE.gv.reads.json` and unmodified CLI output `SOURCE.gv.binding.json`
  beside `SOURCE.gv`. Use simple ASCII file names. Bind at least one pinned
  library. The kit verifies these files and rebuilds the package before each
  launch. A saved inspection by itself cannot approve a request.
- Each run allows 65,536 retained calls including pure fold steps and
  100,000 iteration visits. A host limit is reported separately from
  a Give failure. The editor records the first 4,096 events. A longer
  request can still finish with a known host result, but a partial history
  cannot be replayed.
- A dependency closure with read declarations uses `give.module.v36`.
  [Module rules](../LanguageChecks/Modules.md) describe the difference
  between the closure and the selected entry's requirements. A read pin
  cannot be used for standalone scalar linking. Use `give inspect-effects`
  for a [retained package](../DeveloperPreview/Async.md). General numeric
  CIL, Native AOT and Wasm deployment requires a supported plan.
