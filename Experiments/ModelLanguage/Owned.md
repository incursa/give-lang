# Edit a checked application without its source

Open [GuestList.gasm](../../examples/learn/GuestList.gasm) next to [GuestList.gv](../../examples/learn/GuestList.gv). Both declare a private helper, pass a list of lines to it and return one string from a public entry. You can write the first file by hand. A [Python producer](author.py) builds the same compact program without parsing either file.

`./give model owned INPUT NEW_OUTPUT` converts between an entry package (`.json`), readable text (`.gasm`) and compact bytes (`.gmb`). Choose a new file for each output. The [converter](Tool/Program.cs) reads the result back and compares the normalized package before saving. It has no source compiler, executor or host permissions. Run the examples from the checkout root with .NET 10 and Python 3.

## Start with a listing

```sh
mkdir -p tmp
d=$(mktemp -d "$PWD/tmp/owned.XXXXXXXX")
./give model owned examples/learn/GuestList.gasm "$d/guests.gmb"
./give model owned "$d/guests.gmb" "$d/guests.json"
./give model owned "$d/guests.json" "$d/guests.gasm"
printf '%s\n' '{"id":"1","entry":"Invitations.main","args":[" Lin \nAda\n Lin\n   "]}' |
  ./give serve "$d/guests.json" --checked
```

Look for `"value":"Ada\nLin"` with no provider calls or publication. The [request host](../RequestHost/) reads the normal checked package. The last conversion gives you canonical text, including private definitions. Comments, indentation and declaration order can change during normalization.

Compare the three authors of the program.

```sh
python3 -B Experiments/ModelLanguage/author.py --guests > "$d/python.gmb"
./give package examples/learn/GuestList.gv > "$d/source.json"
./give model owned "$d/source.json" "$d/source.gmb"
cmp "$d/guests.gmb" "$d/python.gmb"
cmp "$d/guests.gmb" "$d/source.gmb"
```

In `"$d/guests.gasm"` replace `lines.trim(%1)` with `lines.nonempty(%1)` and `lines.nonempty(%2)` with `lines.trim(%2)`. The altered program accepts the same arguments. It drops empty lines while a line containing three spaces still counts as nonempty. Trimming turns that line into an empty guest.

```sh
./give model owned "$d/guests.gasm" "$d/changed.json"
printf '%s\n' '{"id":"2","entry":"Invitations.main","args":[" Lin \nAda\n Lin\n   "]}' |
  ./give serve "$d/changed.json"
```

The new value is `"\nAda\nLin"`. Change `lines.sort(%4)` to `lines.sort(%1)` in the public body and try converting again to a fresh file. The verifier rejects the call because slot 1 is text. A list of lines is required.

## Keep a console obligation

Use the same directory to convert the complete [invoice application](../../examples/invoice/Invoice.gv) in its original format. Select the earlier lowering explicitly to keep the slot numbers in this exercise.

```sh
./give plan --legacy-text examples/invoice/Invoice.gv > "$d/invoice.json"
./give model owned "$d/invoice.json" "$d/invoice.gasm"
./give model owned "$d/invoice.gasm" "$d/invoice.gmb"
./give model owned "$d/invoice.gmb" "$d/restored.json"
printf 3 | ./give run-plan "$d/restored.json" -
./give inspect-route "$d/restored.json" Store.main
```

Expect `Invoice 375 cents`. In `Store.main` the constructor `make(%1, %2) after (%5)` waits for the nonnegative check. The status comes from `result %33`. The write is a separate `complete (%32)` obligation. A negative quantity fails the contract and prevents the write. Deleting the completion list produces an invalid listing even though the status is still available.

The older plan builds `"Invoice "` from scalar constants and concatenations. The owned converter preserves those instructions. With the new default, each quoted string is [one text constant](Text.md). Compare the two listings. Both still require the nonnegative check and an ordered write.

```sh
./give plan examples/invoice/Invoice.gv > "$d/current.json"
./give model text "$d/current.json" "$d/current.gasm"
./give model text "$d/current.gasm" "$d/current.gmb"
./give model text "$d/current.gmb" "$d/current-restored.json"
printf 3 | ./give run-plan "$d/current-restored.json" -
```

## Which fields run

[Send.gasm](../../examples/invoice/Send.gasm) is an independent example. Its host must supply all four declared providers even if an invocation never asks for an attachment. The [checks](Checks/OwnedChecks.cs) supply in-memory providers. The default request host has no authority over them.

| Inputs or edit | Required observations |
| --- | --- |
| Quantity 3, flag 0 | Return 375. Audit 3 before printing `375`. Leave both reads dormant. |
| Quantity 3, flag 1 | Read the note once. Print `375 cents` after the audit and note. Never read the attachment. |
| Negative quantity | Fail validation and drain the independent audit. No note, attachment or print. |
| Demanded note fails | Preserve that failure and the audit. No print. |
| Audit fails | Block the subsequent print on the same resource. |
| Add `after (%11)` to the price call | Demand the entire invoice before calling the helper. A failed attachment now matters even with flag 0. |

A projection requests a field after the receiver's prerequisites. A success edge to a product requires all its fields to settle successfully. The example makes validation explicit with `require` and `after`. A layout alone carries no evidence that the values passed a predicate. The [receiver design](../Computation/LanguageCoverage.md) discusses the additional guarantee needed at a new source-language boundary.

## What the experiment admits

`numeric` selects the original [checked profile](Profile.md). `owned` selects `give.model.0 checked.owned.1` with an independent [compact tag and type table](Format.md#owned-entry-extension). Both require checked arithmetic. The original API overloads still select the numeric subset. Readers reject an unexpected profile. A normal checked JSON package has its existing schema and must pass the selected subset's checks. Bare plans and legacy wrapping slots have no such checked contract.

The extension covers `give.entries.v1` and local products in `give.entries.v3` within the [profile limits](Profile.md#experimental-subset). It supports integers, Boolean values, text, bytes, lines, local records, pure helpers, import declarations, guard polarity, successful prerequisites, ordered claims and completion. Preserve nested nominal identity even when layouts coincide. Records stay private to the package. A public caller or host operation exchanges only the six built-in types. The existing executor validates and snapshots owned arguments. This profile rejects an embedded library. For scalar compositions, port pins, private views and bounded folds, use the [linked experiment](Linked.md). Neither profile defines closures, general loops or asynchronous continuations.

Both representations remain experiments. They carry program behavior. They confer no permissions and make no claim to preserve a source edit, a cryptographic pin, a proof, an active request or the human spelling of a type alias. Keep the original file for exact-byte comparisons.

## Reproduce the checks

```sh
sh Experiments/ModelLanguage/check.sh
```

The [isolated test](standalone.py) builds against an empty package feed without any Give source. The [round trips](Checks/Program.cs) compare normalized JSON, canonical text and bytes in both directions. The execution checks exercise both readers and both checked and proof-guided runners. The [instruction cases](Checks/OwnedInstructions.cs) independently assemble bytes for codes 17 through 61, including a projection after a two-leaf field. The [rejection cases](Checks/OwnedAdversarialChecks.cs) cover invalid names, record depth and width, conflicting layouts, imports, fields, ordered predecessors, wrong profiles, all truncated prefixes and single-bit changes to two programs. A single-bit change can describe another valid program. Every accepted neighbor must reproduce its own bytes through text.
