# Typed record connections

Build the [four-part application](Application.json) from the root with .NET 10.

```sh
mkdir -p tmp
./give compose Experiments/RecordInputChecks/Application.json > tmp/decimal-records.json
printf 1.345 | ./give run-entry tmp/decimal-records.json Api.Total -
printf '%s' '{"type":"PriceAndFee","fields":{"scale":"3","coefficient":"1345","feeCents":"10"}}' | ./give run-entry tmp/decimal-records.json Api.FromRecord -
dotnet run -c Release --project Experiments/RecordInputChecks
```

[Parse](Parse.gv) converts text to Decimal. [Fee](Fee.gv) computes 7.5% rounded
to cents and emits PriceAndFee. [Add](Add.gv) adds those amounts and [Format](Format.gv)
writes the result. Both commands print `"1.445"`. FromRecord trusts the supplied
fee. It checks arithmetic and representation but does not reprice the order.
The four main bodies occupy 59, 179, 170 and 55 local slots. The older
[byte example](../DecimalPipeline/) packs amounts manually.

A `give.scalar.v6` parameter describes a concrete record by name and ordered
owned fields. The consumer requires the declared field set and types, accepts
keys in any order, snapshots arrays and checks inherited requirements even
when the function ignores the argument. The CLI takes JSON with decimal
strings for int and long, base64 for bytes, strings for text and string arrays
for lines. Abstract views, borrowed slices and outcome wrappers cannot be
inputs. The buffered CLI accepts at most 1 MiB.

A nested input or publication selects `give.scalar.v8` or, with [text constants](../ModelLanguage/Text.md), `give.scalar.v9`. The record descriptor
uses parenthesized child layouts, for example
`record.Period.start.(Instant.ticks.long).end.(Instant.ticks.long)`.
Every record has an ASCII identifier and one or more uniquely named fields.
A name must have one layout throughout the tree. The implementation accepts
200 characters per identifier. Historical layouts
support 16 levels and 64 scalar leaves. A larger layout requires
`give.scalar.wide.v1`, `give.composition.wide.v1` or `give.entries.wide.v1`
as applicable, including any containing library. The current reader accepts
up to 32 levels. It derives the leaf count from the descriptor. The
compiler checks that the expanded descriptor fits a host string before
allocating leaf vectors. It also counts the storage for nested descriptors
and leaf references against the host memory budget. A wider layout can use finite loops. Changing
a version tag cannot make an earlier profile accept a larger shape. Scalar
`Field.i` and publication operands use depth-first leaf order. The JSON
form repeats the same `{"type":"Instant","fields":{"ticks":"7"}}` structure
at each record field. The compiler gates the entire entry on nested
validators in field order, then the containing validator. A malformed shape
fails at admission. A domain violation fails the contract. A module pin
on a port applies to children, including projections in retained calls.

A direct field read can use two slots even for 256 child records. The host
still admits a complete, owned value. The compiler keeps projections for
all required child validators and whole-record publications. Each emitted
scalar body has a separate 256-slot budget. A 256-leaf identity return
cannot fit its input, all projections and publication into that body.
The numeric ABI accepts at most 64 input leaves. See
[the input controls](../ScaleChecks/records.py) and
[wide records with iteration](../ExpressionChecks/WideChecks.cs).

When a library declares a port type, `give.composition.v2` (v3 with text constants) carries its module
SHA-256. Both ends must agree. A part may name a source library, or supply
`module` and `moduleSha256` for a previously packed library. A name change or
source edit changes the digest even if the layout stays compatible. Local
PriceAndFee uses only its declared name and ordered layout. Standalone plans
carry no module provenance. Treat the linking manifest and selected code as
trusted inputs. Digests establish equality, not authorship.

Run `python3 -B Experiments/RecordInputChecks/cli.py` after Release builds of
Library and RecordRunner. It checks module identity, malformed inputs and
.NET and JavaScript evaluation of the same source-generated projection.
