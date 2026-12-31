# Shipping tariffs

[Tariffs.gv](Tariffs.gv) imports the ordinary Give [dictionary](../../examples/collections/Dictionary.gv).
The keys are exact strings. The two dock names differ by one carriage return. A free pickup
costs zero and a missing quote returns −1. Rates require nonnegative cents and positive days.

The program builds its initial routes at compile time. A caller can add a new route or
replace a rate at an existing position. The manifest visits entries in insertion order
with Size, KeyAt and ValueAt. Reprice returns the original and updated manifests together.

[FrozenTariffs.gv](FrozenTariffs.gv) uses a [second library](../../examples/collections/FrozenDictionary.gv). Integer zones can cover a small area or span the full signed domain. City rates, gaps, explicit replacement and extreme dense keys work at zero runtime visits. Remote zones keep an ordered search subject to the caller’s budget. The same `Build` method serves initialization and `RuntimeQuote`. Follow the [requests](../DeveloperPreview/Language.md#choose-a-direct-lookup-at-build-time) and [independent guard checks](DenseIndexChecks.md).

[HashTariffs.gv](HashTariffs.gv) exercises a dense label set, two colliding sparse tables and an unindexed small area. [Try a fee lookup](../../examples/collections/README.md#sparse-integer-and-character-keys). The [checks](HashChecks.cs) independently reconstruct the index and compare both runners, including probes, quotas, invalid fallbacks, private edits and published column sizes. [Direct.gv](Direct.gv) preserves the previous module source for [reproducible comparisons](../FastId/specialize.md).

Run from the repository root with the .NET 10 SDK.

~~~sh
dotnet build Experiments/DictionaryExamples -c Release -m:2 -nr:false
dotnet Experiments/DictionaryExamples/bin/Release/net10.0/DictionaryExamples.dll
~~~

The checks use fixed expected values for checked and prepared execution. They compare
package bytes across input order, module v15 replay and incremental edits. Other cases
exercise a dormant fallback, an invalid unused constant, contract failures, and refusal
under each zero build quota with and without a previous package. The test computes a
pin from the shared source during the run. It checks replay consistency and does not
establish the provenance of that source.

## Growing index

[Count deliveries](../../examples/collections/inventory/movements/README.md)
in first-seen order. After the build above, run the [index checks](IndexedChecks.cs).

~~~sh
dotnet Experiments/DictionaryExamples/bin/Release/net10.0/DictionaryExamples.dll --index
DOTNET_GCHeapHardLimit=0x20000000 dotnet Experiments/DictionaryExamples/bin/Release/net10.0/DictionaryExamples.dll --large-index
~~~

[Entry updates](EntryChecks.cs) keep the searched key and its dictionary
together. `"Aa"` and `"BB"` share a bucket. Opening the older key and
updating its value once saves four visits compared with separate
`GetNameOr` and `SetName` calls. Two visits scan the name and two follow
the collision chain. The check exercises the measured limit and one
fewer visit on the checked, prepared and generated column paths.

The second command adds 32,768 distinct typed bins and a separate batch
of 4,096 distinct [text keys](TextIndexChecks.cs) under a 512 MiB managed
heap limit. Both modes receive the same array and enough host budget for
the batch. The smaller checks include collisions, resizing, duplicate keys,
both integer extremes, out-of-range positions, preserved snapshots, local
and pinned libraries, tampered metadata, visit quotas, canceling a request
and running the next one. The heap limit applies to the .NET process.
Give's call and visit budgets are independent. The
[word counter](../../examples/collections/words/README.md) also checks
64 colliding names, exact string comparison, record values, a zero value
with a failing fallback, and two libraries plus a caller.

## Scoped tables and tree builders

[Follow a name from the parser to its declaration](Builders.md) or use
the same collections to price nested cartons under two sets of rates.
The focused runner accepts `--filter passes` for these examples and the
library checks. Use `--filter pairs` for the [league fixtures](Fixtures.gv).

[Track bindings by ID](Slots.md) with `--filter slots`. The checks cover
scope exit, assignments to inherited rows and pooled inventory at several
stockrooms.

[Trace locals in parsed Give functions](Slots.md#trace-local-bindings-through-the-parser)
with `--filter locals`. The browser compiler checks share the same inputs,
including invalid assignments and out-of-scope names.

[Order calls or assembly jobs](Dependencies.md) by prerequisite. Use
`--filter calls` for the parser example or `--filter dependencies` for
the collection and batch checks. Both are included in `--filter passes`.

[Check a 32-member set](IdSets.md) with `--filter ids` or run the same
Give operations through a trusted offline WebAssembly compiler.

[Edit a sparse row of parser actions](ArrayEdits.md) with `--filter edits`.
The row combines an ID set with an array of records containing reduction lists.

[Keep work in arrival order](Queues.md) with `--filter queue`. Hand a batch
to the next pass, drop a processed prefix or keep an earlier version for reuse.
Run `--filter routes` for [shortest delivery routes](Queues.md#find-a-shortest-path)
using the same queue.

## Repeated scans

[Run the small example](../../examples/collections/words/README.md#update-an-index-repeatedly)
first. With the Release library tool already built, run the [larger
comparison](repeated_names.py) from the checkout root.

~~~sh
python3 -IB Experiments/DictionaryExamples/repeated_names.py --large
~~~

The script runs fresh processes with a 512 MiB managed heap limit and
an independent count of scans of `part103`. Expect 128 hits at 32,768
scans and 7,813 hits at two million. Omit `--large` for the smaller batch.
The input columns have 256 distinct spellings throughout. A scan limit
doesn't set the maximum number of names that fit in a single column.

[RepeatedIndexChecks](RepeatedIndexChecks.cs) compares the unobserved
call with an observed run that visits each loop directly, both before
and after specialization. Exactly that number of visits must suffice.
One fewer must stop the request.

## Full unsigned keys

[Weights](../../examples/collections/ids/README.md) keeps a scalar
`ulong` key and a record value. [WideChecks](WideChecks.cs) puts 40 keys
with the same routing code through insertion, replacement and missing
lookups. The original and specialized models run through both entry
schedulers and the in-memory CIL compiler. The ordinary ordinal operation
still refuses an unsigned 64-bit key. The word operations have an explicit
`ulong` parameter and compare the complete key.

## Replace a value by its current position

[Receiving](../../examples/collections/receiving/README.md) looks up a dock
by name and appends its parcel tag. [PositionChecks](PositionChecks.cs)
covers the original and updated dictionaries after growth. A position
outside the new dictionary fails with `Contract` before a failing item.
Reading an invalid old key first gives `Bounds`. Observing just the new
size or looking up a name can skip the replacement value.

[Shipments](Shipments.cs) compares the Give result with ordinal grouping
of the input. Vary the number of arrivals independently of the number
of docks, including empty and supplementary names and tags up to the
largest `ulong`. Check the public collections directly and the result
of passing them to Gate. Reload the two modules together and reject a
changed dependency, forged storage declaration or private type reference.
