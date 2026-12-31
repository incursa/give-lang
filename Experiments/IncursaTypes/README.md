# Incursa.Types in Give

These are runnable slices of the Incursa.Types API at revision
`d6ce1c8392aa76149374b08d9cdb97c66d5f2084`. The normal build needs only
the Give checkout and .NET 10. Node runs a second interpreter against the
same emitted plans. See also [calendar and fixed durations](../TypesBcl/)
and [Platform transitions](../PlatformStudy/).

## Try a quote

From the checkout root, build [the application](Application.json) once.

```sh
mkdir -p tmp
./give compose Experiments/IncursaTypes/Application.json > tmp/types.json
printf '%s' '{"type":"Quote","fields":{"amount":"1345","amountScale":"3","rate":"75009","rateScale":"6"}}' |
    ./give run-entry tmp/types.json Api.Price -
```

The amount 1.345 becomes 1.34. The rate 0.075009 becomes 0.0750. Applying
it gives 0.1005, which rounds to a 10-cent charge.

```json
{"type":"Charge","fields":{"cents":"134","tenThousandths":"750","chargeCents":"10"}}
```

[Money.gv](Money.gv) builds a local `Terms` record with distinct Money and
Percentage fields. Money rounds to even and Percentage truncates the **ratio**
toward zero at four decimal places. A negative rate and a rate above one are
both valid. The owned `Normalized` result is the input to [Charge.gv](Charge.gv).
The `Api.Normalize` and `Api.Price` entries share that first definition.
Both parts link [Decimal.gv](../../examples/give/Decimal.gv). Use the
application manifest to supply that module. The pieces are independently
budgeted. Expanding both stages as one scalar body exceeds the 256-slot limit.

The input coefficient, normalized cents, ten-thousandths of a unit and output
cents must each fit a signed 64-bit integer. Scales are 0 through 18. The
fixed-width port may reject values representable by CLR decimal. It covers
normalization and percentage application. Currency conversion, formatting,
culture-specific parsing and the remaining operators are outside this study.

## Compare three periods

```sh
printf '%s' '{"type":"Query","fields":{"start":"0","end":"2","tick":"2","otherStart":"1","otherEnd":"1","thirdStart":"2","thirdEnd":"4"}}' |
    ./give run-entry tmp/types.json Api.Query -
```

[Period.gv](Period.gv) uses UTC ticks from year 1 with an exclusive end.
The queried tick is outside the first period. An empty period strictly
inside it overlaps according to the original two-inequality predicate.
The third period touches the first at its end and does not overlap it.
The result fields are JSON Booleans, except for `endInclusive` which is
a decimal string. The port covers ordered endpoints and these queries,
without local-time conversion or calendar-relative operations.

[LegacyPairs.gv](LegacyPairs.gv) preserves the earlier integer implementation
that failed record expansion. It now fits because a projection may reference
an existing scalar slot under the same guards and equivalent completion gates.
The tests compare both versions against the same oracle.

## Replay and measure

```sh
mkdir -p tmp
dotnet run -c Release --project Experiments/IncursaTypes -- tmp/types.jsonl
node Experiments/IncursaTypes/check.cjs tmp/types.jsonl
```

The executable compares 9,268 cases in each of two modes, fully checked
and proof-guided. It verifies field types, exact values and fault categories.
The period cases include all assignments of six endpoints drawn from
0 through 3. Pricing covers midpoint ties, signed truncation, seeded scale
combinations and rejected inputs. Run the optional comparison against a
locally built Incursa.Types assembly with an absolute path.

```sh
dotnet build Experiments/IncursaTypes -c Release -m:2 --artifacts-path "$PWD/tmp/reference" \
    -p:IncursaTypesAssembly="$PWD/../types/Incursa.Types.Tests/bin/Debug/net8.0/Incursa.Types.dll"
dotnet tmp/reference/bin/IncursaTypes/release/IncursaTypes.dll
```

This separately checks the oracle against 4,100 calls to the original Period
API and 1,063 valid calculations using Money and Percentage. Five additional
pricing cases exercise Give representation limits only.

[Metrics.cs](Metrics.cs) writes `tmp/types.jsonl.metrics.json` alongside
the vectors. Eight samples per program rotate the starting order. Each
includes source reading, binding, any linking against an already loaded
module, lowering, wire round trip and proof construction on a warm runtime.
The file includes per-operation counts, fold sizes, proof counts, elapsed
time and current-thread managed allocation. It excludes application startup,
module preparation and domain execution. Only correctness and main graph
growth gate the suite. Compare timing distributions on the same host.
