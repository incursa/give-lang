# Update one Give binding

[Adjustments.gv](../../examples/learn/Adjustments.gv) starts with a checked price of 625 cents. A charge changes the local order to 700. The caller keeps that value in `before` and passes the local order to a discount helper. Run these commands from the repository root.

```sh
./give test examples/learn/Adjustments.gv
printf 50 | ./give run examples/learn/Adjustments.gv -
./give plan examples/learn/Adjustments.gv
```

The five tests cover normal discounts, zero, a validator failure and checked overflow. A discount of 50 prints `"Before 700, after 650, standard 625"`. The plan uses ordinary values. The initial charge of 125 was evaluated when the compiler built `Standard`.

## Mark the target at both ends

```csharp
private record Receipt {
    int cents;
    requires Nonnegative;

    mut operation void Charge(int amount) {
        self = Receipt(self.cents + amount);
    }
}

private void Discount(int amount, mut Receipt order) {
    order = Receipt(order.cents - amount);
}
```

`mut order.Charge(75);` marks the receiver. Inside `Charge`, assigning a new receipt to `self` supplies the next value of `order`. The other spelling, `Discount(50, mut order);`, marks the second argument. A read-only receiver can also supply an operation such as `source.CopyTo(mut target);`. The [snapshot tests](Values.cs) exercise both forms and repeat the same local in a writable and a read-only position.

Each call is a complete statement with exactly one writable place. The declaration uses `void` and has an implicit result equal to the final value of the marked binding. Omit an explicit `return`. Within the helper, an assignment replaces that binding. At the call, only the named local or forwarded writable parameter receives the result. A receiver marker on a concrete record makes its `self` writable. The other inputs and any earlier aliases keep their old values.

## What you can observe

* Initialize a local from a constant, update the local and read the original. Only the local changed. Trying `mut Standard.Charge(75);` directly gives `GV2043`. A field, an index, a temporary, a captured outer binding, an ordinary input, a borrowed view or an iteration variable cannot be the target.
* Try `order.Charge(75);` without the receiver marker. The compiler reports `GV2093`. A missing argument marker on a free call, a second marker or a nested writable call gives `GV2100`. Ordinary uses of the names `mut` and `void` remain valid.
* Set the discount to 701. Reading the discounted price demands construction and the nonnegative validator, so the result is `Contract`. Give still uses demand evaluation. An unused replacement can remain dormant. Materialization of a constant demands all its fields and validators. Replacing a value does not grant host authority or change ordered calls.
* A local predicate can capture the previous value. No reference to the caller's writable slot can escape. Marked helpers cannot be service entries, generic definitions, validators, dispatch implementations or implicit callback providers. Call them from an ordinary function.

## How it travels

The compiler lowers a marked statement to a checked replacement of the named value. There is no runtime pointer or write instruction. The [six paired deployment examples](../NumericWasmChecks/updates.cjs) compare marked calls and explicit value assignments with .NET and JavaScript. Four examples produce identical CLR and Wasm programs for both spellings. Runtime array append and replacement need the checked host and give `GV3010` on the numeric target.

Pure scoped [modules](../ExpressionChecks/update_modules.py) use `give.module.v17` and record the zero-based writable position, including a receiver at position zero. The existing theorem and predicate labels v18 and v19 cover mixed sources and include the writable position when present. Changing the position invalidates callers even when both types match. A [source bundle](../ExpressionChecks/updates.py) requires `give.bundle.v24` for a marked declaration or call, including a dormant one. Sources that also declare proofs or use the predicate syntax take v25. Older programs keep their existing pins.

```sh
dotnet run -c Release --project Experiments/UpdateSyntax
dotnet run -c Release --project Experiments/UpdateChecks
mkdir -p tmp
d=$(mktemp -d tmp/updates.XXXXXXXX)
node Experiments/NumericWasmChecks/updates.cjs "$d/models"
```

See [the language guide](../DeveloperPreview/Language.md#update-a-receiver-or-argument) for the statement forms and [the editor walkthrough](../Editor/README.md#inspect-a-writable-call) for navigation and repairs.
