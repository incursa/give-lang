# Decimal fee pipeline

This splits [OverBudget.gv](../DecimalChecks/OverBudget.gv) into four separately compiled Give consumers of the [Decimal library](../../examples/give/Decimal.gv). The binding for each file uses the same pinned module. Each plan has its own graph budget and its own fold helpers. No Decimal arithmetic or byte conversion is delegated to the host in the application.

From the checkout root with .NET 10 and the ScalarComposition and CompositionRunner APIs installed, run the tests and a price example.

```sh
dotnet build Experiments/DecimalPipeline -c Release -m:2
dll=Experiments/DecimalPipeline/bin/Release/net10.0/DecimalPipeline.dll
dotnet "$dll"
dotnet "$dll" demo 1.345
```

Use `dotnet "$dll" export` to emit the entire reusable `give.composition.v1` document on standard output.

The demo prints `1.445`. The original price keeps all three decimal places. Only the 7.5% fee is rounded to hundredths, once, with ties to even. The sum keeps the larger of the input scale and two. For example, `0.20` yields `0.22`, while `0.600` yields `0.640`.

## Stage contract

One amount is exactly nine owned bytes. Byte zero is a decimal scale from 0 to 18. The remaining eight bytes are the signed two's-complement coefficient in big-endian order. The pair is the original amount followed by a fee with scale two. All byte consumers check the exact input size before slicing. The scale invariant is enforced when constructing the Decimal. This wire layout is local to the example.

| Scalar part | Input | Output | Main slots on 421ddd1 |
| --- | --- | --- | ---: |
| [Money.Parse](Parse.gv) | Decimal text | Amount | 69 |
| [Money.Fee](Fee.gv) | Amount | Price and fee pair | 197 |
| [Money.Add](Add.gv) | Price and fee pair | Amount | 207 |
| [Money.Format](Format.gv) | Amount | Decimal text | 70 |

`Api.Total` uses all four stages. `Api.Normalize` reuses Parse and Format. `Api.FromPair` reuses Add and Format for caller-supplied price and fee pairs. It checks their structure and the fee scale. It makes no claim that a caller-supplied fee was computed at 7.5%. A caller requiring that calculation should use Total.

The checks round-trip the scalar plans and composition, compare checked and proof-guided execution, and use independent BigInteger rational arithmetic and big-endian encodings. They cover every permitted scale, both signed extremes, midpoint rounding in both directions, malformed inputs, fee and sum overflow, cancellation by an opposite-signed amount, byte ownership and a pre-cancelled call. The original failure type is inspected through GetBaseException. The tests distinguish overflow while parsing, computing the fee and adding the fee by asserting the entry, failed part and zero-based call ordinal.
