# Decimal in Give

The [complete Give module](../../examples/give/Decimal.gv) uses an ordinary immutable record, a structural view, two opt-in interfaces and named operations. All arithmetic, validation, rounding, parsing and formatting are written in Give. The C# program binds and tests the source. BigInteger is used only for the independent oracle.

## Reproduce

Use .NET 10 at the root of this snapshot. The JS run also requires Node. The tests pin each module, round-trip the plans and run with and without proof-based check elimination. The vector file is generated from the oracle and includes serialized plans.

```sh
dotnet build Experiments/DecimalChecks -c Release -m:2
dll=Experiments/DecimalChecks/bin/Release/net10.0/DecimalChecks.dll
dotnet "$dll" demo -1.355
dotnet "$dll" --vectors vectors.jsonl
node Experiments/DecimalChecks/check.cjs vectors.jsonl
dotnet "$dll" probes
```

The demo prints -1.36. The JS interpreter accepts the numeric and byte plans. Text wrappers run on .NET. The probes check current diagnostics, separately from the conformance suite, so a future language improvement can be examined independently.

## Reading the examples

[Addition.gv](../../examples/decimal/Addition.gv) is a complete small program with every predicate included. Two records use a single Add implementation. The field order differs. Price explicitly opts in, while Decimal also inherits a shape. Supplying 125 cents returns 150. The Add operation in this introductory example requires matching scales.

[Normalize.gv](../../examples/decimal/Normalize.gv), [Triple.gv](../../examples/decimal/Triple.gv) and [Quotient.gv](../../examples/decimal/Quotient.gv) are consumers of the larger Decimal module. The test harness links the declarations for you. To read or run one as a single Give source, concatenate the complete module followed by that consumer.

## Numeric contract

- A value is the signed 64-bit coefficient divided by ten raised to the scale, an integer from 0 through 18. All coefficients are valid. Give currently passes every field to a shape predicate, including the unconstrained coefficient. A demand for either field checks the inherited scale constraint.
- DecimalLayout permits structural Compare and Rescale. Compare returns -1, 0 or 1 by numeric value, ignoring trailing fractional zeros. AdditiveDecimal requires explicit participation for Add, Subtract and Negate. DecimalArithmetic inherits those operations and adds MultiplyTo and DivideTo. Numeric operations return Decimal. A matching layout alone cannot opt a record into arithmetic.
- Add and Subtract preserve the larger scale. Split the finer amount into a quotient and remainder before aligning. This permits cancellation even when scaling the coarser input alone would overflow. AddSameScale requires equal scales. Negate preserves scale.
- MultiplyTo, DivideTo and Rescale use an explicit output scale with a single rounding decision, nearest with ties to even. MultiplyTo computes an exact product of up to 38 digits in base 10^9 and then keeps the guard digit and whether anything later was nonzero. The first fold step assembles the product, keeping the caller within its graph budget. DivideTo reduces partial remainders before adding, avoiding overflow when the denominator is large. Negative magnitudes accommodate the minimum signed coefficient. Positive and negative zero have the same representation.
- Every operation checks overflow at the requested scale. There is no automatic scale reduction to salvage an out-of-range coefficient. Division by zero and overflow are distinct failures. An invalid scale fails a contract. This model has a smaller range than a decimal with a 96-bit coefficient.
- ParseDecimalBytes and ParseDecimal accept the ASCII grammar `[+-]?[0-9]+([.][0-9]{1,18})?`. FormatDecimalBytes and FormatDecimal keep exactly the stored fractional digits, dropping a leading plus, redundant integer zeros and a negative sign on zero. Invalid syntax fails a contract, excessive coefficient magnitude overflows, and FoldBytes limits inputs to 65,536 octets. The first demanded failure wins. FinishDecimal uses a postcondition so even a scale-only consumer observes coefficient overflow.
- Give exports every helper in this snapshot. Scanner, Printer, Division and ProductDigits describe algorithm state. A future library surface should keep them private.

## Provider experiment

[Providers.cs](Providers.cs) substitutes the [alternative RoundEven](Halves.gv) before packaging. The default compares a remainder with its complement. The alternative compares it against half the denominator and checks parity for exact ties. Their exported type, function and contract metadata match. They bind separately under distinct pins. The consumer stays unchanged.

For each implementation the serialized plan for a member call exactly matches the direct function call. The two providers produce different plans. This establishes a specific absence of additional dispatch nodes. Contract checks still execute and this experiment measures no execution times. This test selects one linked module at a time. The [complete rounding example](../../examples/decimal/Providers.gv) selects a default or an override from the same saved plan. Both implementations receive the same public view, and the shared postcondition checks the signed residual and parity. Run both targets from the repository root.

```sh
mkdir -p tmp
dotnet run --project Experiments/DispatchChecks -c Release -- tmp/dispatch.jsonl
node Experiments/DecimalChecks/check.cjs tmp/dispatch.jsonl
```

The typed signature form supports fieldless interfaces. The legacy named-operation shorthand still expects fields. [Receiver-relative operations](../LanguageChecks/Dispatch.md) can retain a known concrete type. Interchangeable nominal identity across separate modules remains open.

A deliberately wrong test provider rounds every exact tie away from zero. It passes the same metadata and result-scale checks but turns 1.345 into 1.35 where the reference yields 1.34. Public contracts need observable semantics and common conformance vectors, including edge cases. Matching declarations alone cannot establish substitutability.

## Current language boundaries

[LanguageProbes.cs](LanguageProbes.cs) contains complete consumer probes. Each links against the Decimal module.

| Diagnostic | Observation |
| --- | --- |
| GV2004 | The old named-operation shorthand needs fields. Use a typed signature for a fieldless contract. |
| GV2011, MS5103 | Helpers require unique names. Typed operations let separately named helpers supply alternative implementations. |
| MS3058 | The explicit interface participation rule is enforced as intended. |
| MS5108 | Arithmetic operators accept built-in numbers. Use Decimal helpers for user types. |
| MS5111 | The full receipt exceeds one scalar body. Current standalone builds use a retained record transform when the adapter and each helper fit. |

[The original fee calculation](OverBudget.gv) parses the price, adds a 7.5% fee rounded to two places and formats the total. It now fits in 26 retained bodies. Every body stays within the existing limit of 256 activities. The checks reload the transform and run both schedulers on eight inputs, including ties of both signs, an invalid price and overflow.

[Receipt](Receipts/Receipt.gv), [Total](Receipts/Total.gv) and [Itemized](Receipts/Itemized.gv) exercise record output, a round trip of the Decimal record and a conversion to a different output record. The [receipt checks](Receipts/ReceiptChecks.cs) preserve the earlier Decimal library pin, reload the exact transform and compare both schedulers against independent decimal arithmetic. Each scheduler handles 27 prices, including seven late overflows with no partial receipt. See [the process format](../ScaleChecks/README.md#record-inputs-and-results).

The suite also checks direct field projection after a member call. Current contracts can enforce a common public layout and behavior. A separate [Self example](../../examples/give/Amounts.gv) requires both operands and the result to share one concrete type. The Decimal probes also execute a successful whole-record attempt, verify the published fields and require an invalid scale to produce no partial amount.
