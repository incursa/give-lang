# Give libraries for typed values

[Parsing and formatting](Parsing/README.md), [characters](Characters/README.md) and [binary words](Binary/README.md) are ordinary Give sources. [Storage](Binary/Storage.gv) uses two of these libraries for signed and unsigned storage keys. [FastId](../../examples/fastid/library/README.md) uses all three.

[JSON string tokens](Json/README.md) decode escapes, report malformed input by scalar position and write a quoted label. [Padded hexadecimal fields](Radix/README.md#padded-hexadecimal-fields) keep leading zeroes and the full width of a parcel ID.

The [domain checks](DomainChecks/) also exercise the complete calendar, UUID and decimal libraries in namespaces. They keep views and operations private and expose four scalar functions per library. Source, sealed and linked consumers exercise the same values and failure categories.

## Incursa.Types calendar and fixed-duration subset

[Calendar.gv](Calendar.gv) is a reusable Give source module. Each consumer links
against it separately. The host pins the module, round-trips the scalar plans,
and runs the same cases with checked and proof-guided evaluation. It also
passes a parsed FixedDuration record directly to a second Give program.

From the Give checkout root with .NET 10, run the comparison and two examples.

```sh
dotnet build Experiments/TypesBcl -c Release -m:2
dll=Experiments/TypesBcl/bin/Release/net10.0/TypesBcl.dll
dotnet "$dll"
dotnet "$dll" month 24-2
dotnet "$dll" duration P1DT2H30M5.125S
```

The examples print `0024-02` and `954051250000` ticks. The independent oracle
uses DateOnly, DateTime.DaysInMonth, DateTimeOffset, TimeSpan and BigInteger.
Cases include all 4,800 months in one Gregorian cycle, the ends of the date
range, invalid widths, extreme offsets, signed arithmetic, protocol failures
and 500 deterministic generated combinations.

| Consumer | Contract | Main slots |
| --- | --- | ---: |
| [MonthOnly.gv](MonthOnly.gv) | Shift a year and month by a signed number of months. Return the offset from January 0001, year, month, day count and UTC start ticks. | 194 |
| [NormalizeMonth.gv](NormalizeMonth.gv) | Parse and print canonical `yyyy-MM`. | 154 |
| [FixedDuration.gv](FixedDuration.gv) | Apply integral weeks, days, hours, minutes, seconds and milliseconds to a UTC tick count. Return elapsed and ending ticks. | 82 |
| [ParseFixed.gv](ParseFixed.gv) | Parse a fixed duration into an owned record with signed 64-bit ticks. | 55 |

## Scope and differences from Incursa.Types

- MonthOnly uses the proleptic Gregorian calendar, years 1 through 9999,
  months 1 through 12 and zero-based month numbers 0 through 119987.
  AddMonths and AddYears reject out-of-range results. Input is exactly two
  or four ASCII year digits, a hyphen and one or two month digits. A short
  year is literal. The reference's broader DateTime parsing fallback,
  conversions and JSON bindings are outside this subset.
- A tick is 100 ns. Elapsed days are exactly 24 hours. UTC start and end
  must be within 0 through 3155378975999999999 ticks since January 1, 0001.
  There is no clock, time zone lookup, daylight-saving adjustment or leap
  second handling.
- ParseFixed accepts 2 through 128 ASCII bytes, case-insensitive. After
  `P`, optional W and D components appear in order. Optional `T` introduces
  H, M and S in order. At least one component is required, and T must be
  followed by a time component. Each component takes digits with an optional
  leading minus. Only seconds accept a decimal point and one to three
  fractional digits. No duplicate units or whole-duration sign is accepted.
  Component values, products and running tick totals use checked arithmetic.
- `PT1M` is one minute. `P1M` and `P1Y` are rejected. Calendar months and
  years require a calendar operation. This is a fixed elapsed-time subset,
  not full ISO duration parsing. It does not reproduce the original nullable
  components, floating-point fractional-unit policies, canonical duration
  formatting or string-based comparison. Whole component inputs can cancel
  to the same elapsed ticks.
- Invalid values fail a Give contract. Overflow remains a distinct failure.
  TryParseMonth and TryParseFixed return typed Attempt results, with error 4
  for contract failures and 1 for overflow. The public exception types of
  the source C# library are not reproduced.

## Language findings

The flat MonthQuery and FixedQuery records adapt today's scalar ports.
Local domain values may be nested. Passing them across a process boundary
still requires an explicit flat record. The checks call `MonthOnly(23989).AddYears(n)`
directly and the month entry chains a factory and an operation. The two
parser fold bodies use 70 and 221 slots. An earlier equivalent rank decoder exceeded the 256-slot
limit (GV3000). Reusable calls inside fold bodies and character literals would
make the duration grammar easier to maintain.
