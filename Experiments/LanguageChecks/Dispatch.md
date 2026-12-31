# Give operation contracts

[Charges.gv](../../examples/give/Charges.gv) is the complete runnable source, including the validator and both providers. Use a single plan for both requests.

```sh
mkdir -p tmp
./give plan examples/give/Charges.gv > tmp/charges.json
printf 0 | ./give run-plan tmp/charges.json -
printf 1 | ./give run-plan tmp/charges.json -
```

The selected record carries 100 units. The default adds the full fee to return 110. The override adds half the fee to return 105. Both require positive fees and positive results. The shared validator checks the receiver even if a provider ignores its input.

## Choosing the declaration

* The original named operation in [Readable.gv](../../examples/refinements/Readable.gv) shares one function. Direct calls and member syntax use the same body.
* A typed operation declares a signature on a shape or interface. Without a default, a supplying record must provide an override. A contract with a typed operation can have zero fields. The [module test](DispatchChecks.cs) packs a fieldless interface alone, then supplies the implementation when linking the consumer.
* A default names an ordinary function. A concrete record can override it. For a signature without `Self`, each implementation must take the declaring view as its first argument and match all remaining parameter and result types exactly. Shape matching is structural. Interface matching requires opt-in. A receiver is exposed as `self` to the operation clauses. Only the postcondition can see `result`.

## What the plan does

The binder resolves a finite set of implementations when linking. A projection adds a private integer selector for each typed operation. A choice of two records keeps the selector with the selected fields. The plan contains ordinary guarded calls and selections, and a target needs no provider registry. The selected body runs on demand. A dormant failing alternative stays dormant. The view and operation preconditions precede the body. A demanded operation result waits for its shared postcondition. Calling a provider helper by its free function name requests that helper's own contract.

Projecting a value to another view carries the operation selectors shared with that view. Converting to a view that omits the operation drops that evidence. A later projection uses the capabilities of the current view. There is no runtime lookup on a hidden original object.

All provider functions use the current pure Give subset. Dynamic selection among linked functions works today. Late loading, effectful callbacks, recovering erased concrete layouts and independent nominal type identity across libraries need additional contracts. An operation name is unique across the link.

Each operation adds a selector to the retained view. Its fields and selectors must fit the record layout. Each distinct provider adds a guarded call. Reusing a provider reuses its selector value. A known receiver can still carry dormant alternatives.

Legacy expansion and original replay allow up to 16 typed operations per view and 16 bodies per operation. Current lowering preserves the same call and guard order for those provider sets. For more providers, it splits the selector range in half at each comparison. Only the selected branch runs. The [dispatch checks](DispatchChecks.cs) exercise inherited operations, shared providers, contract failures and dormant faults through reopened models.

## Conformance

[Providers.gv](../../examples/decimal/Providers.gv) includes the entire signed rounding contract and both implementations. See the [Decimal checks](../DecimalChecks/) for independent midpoint, overflow and selected-failure tests. A matching signature and valid scale alone cannot establish a rounding rule. The contract checks the signed residual and exact ties explicitly.

## Concrete receiver identity

[Amounts.gv](../../examples/give/Amounts.gv) is the entire example. The fieldless Amount interface requires `operation Self Plus(Self other);`. Cents stores one long. Millis stores two ints. Each override receives two values of its own concrete record type and returns that type. Run `printf 100 | ./give run examples/give/Amounts.gv -` to obtain 3350. The conversion into thousandths is explicit in the program.

A relative signature reserves `Self` for the exact receiver record within a link. The compiler substitutes that type in the receiver, all relative arguments and the relative result. It checks shared requirements on the public view before the selected body and checks a demanded relative result against the view and postcondition. Provider fields outside the view are unavailable to shared clauses. The [tests](SelfChecks.cs) cover both layouts, mixed-unit rejection and dormant and failing overrides.

A caller with just an erased Amount cannot supply evidence that two such values have identical representations. Give rejects that call and requires a concrete receiver. A relative operation requires an explicit override on each provider. Shared defaults and dynamic selection remain available for signatures using ordinary declared types.
