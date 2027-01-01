# Write an invoice

Open [Invoice.gv](Invoice.gv) in the [Give 101 workspace](../learn/Language%20101.md) and run it with `3`. Or use a terminal at the checkout root with the .NET 10 SDK.

```sh
printf 3 | ./give run examples/invoice/Invoice.gv -
./give test examples/invoice/Invoice.gv
./give inspect examples/invoice/Invoice.gv
```

One unit costs 125 cents. `Line` checks its inputs, `Total()` performs checked multiplication and `Describe` returns a string. Only `main` writes to the console. Its exit status is separate from the receipt of that write.

| Quantity | Observation |
| --- | --- |
| `3` | `Invoice 375 cents` |
| `0` | `Invoice 0 cents (free)` |
| `-1` | The requirement fails before the write. |
| `17179869` | `Invoice 2147483625 cents` |
| `17179870` | The multiplication overflows before the write. |

The [seven saved cases](Invoice.gv.tests.json) include `{"input":"-1","stdout":"","failure":"Contract"}`. The empty output matters. Moving a write before the check would change what the customer sees. Compare [a receipt that has already printed a line](../learn/Receipt.gv.tests.json) when its calculation fails.

## Make two edits

1. Delete `Total()` after `item.` inside `FormatInt`. Request completion. Select `Total`, include the parentheses and use F12 to jump to its declaration. Moving that declaration above `Quantity` leaves both constructor positions unchanged.
2. Remove `FormatInt` and its parentheses. `item.Total() + " cents"` now adds an integer to a string. The compiler reports `MS5108` on the integer expression and suggests `FormatInt`. Undo this edit. The [editor check](../../Experiments/Editor/tests/give.cjs) exercises both changes.

The paid branch calls `Total()` twice, once inside `IsFree()` and once for formatting. The source spells two occurrences. Try sharing `var cents = item.Total();` in `Describe`, testing `cents == 0` and formatting `cents`. The result should stay the same. Keeping both forms in mind matters when a producer can fail or talk to a provider.

## Check the rules without Give source

[Line.gasm](Line.gasm) is an independent version of the pricing rules. `Store.Total` checks the two operands before multiplying them. `Store.IsFree` calls that definition. A negative input must fail its contract, even when the unchecked mathematical product would overflow.

The [experimental profile](../../Experiments/ModelLanguage/Profile.md) covers the arithmetic and validation. The console application's nominal record, text and stdout capability are outside that profile. Its checked entry package retains them. The test requires the original numeric profile to reject that larger package. Use [the text profile](../../Experiments/ModelLanguage/Text.md) to convert the entire application with `./give model text`. The [owned comparison](../../Experiments/ModelLanguage/Owned.md#keep-a-console-obligation) reproduces the earlier expansion and compares both versions. Try [Send.gasm](Send.gasm) to see a field read, a validator and two ordered writes in a hand-written model.

```sh
mkdir -p tmp
./give plan examples/invoice/Invoice.gv > tmp/invoice-example.json
tool=Experiments/ModelLanguage/Checks
dotnet run -c Release --project "$tool" -- roundtrip tmp/invoice-model examples/invoice/Line.gasm
dotnet run -c Release --project "$tool" -- invoice tmp/invoice-model/Line.gmb tmp/invoice-example.json
```

The first command after the plan assembles and disassembles the rules. The [independent checker](../../Experiments/ModelLanguage/Checks/InvoiceChecks.cs) runs 99 quantity and unit-price combinations against a widened arithmetic oracle. It checks the actual console application at its fixed price for eleven quantities, including zero writes on failure. Both execution modes must agree. The [proposed syntax](../../LANGUAGE_DESIGN.md#the-next-experience-to-evaluate) explores generic constraints and property access. This runnable version uses concrete records and methods.
