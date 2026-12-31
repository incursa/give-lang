# Ordered helper checks

From the repository root with the .NET 10 SDK, run

```sh
sh Experiments/OrderedHelperChecks/run.sh
```

The console project compiles ordinary calls to ordered hooks in current Give
packages, round-trips the plans, and runs both checked and guided execution.
All host grants are explicit. Every provider is an in-memory fake, including
the one named `http`.

The checks distinguish an unused result from an obligatory write, a shared
producer from two occurrences, and source-level serial permission from
per-resource ordering. They cover group joins, skipped arms, cancellation,
fault precedence, projections, and a loop. A transitive edit sequence compares
incremental builds with fresh package bytes and replays the original snapshot.
The capacity fixture checks the same 127 ordered calls at 256 and 257
activities. Both cases preserve the provider sequence and return value.

The suite also changes a provider between ordered and read-only declarations
and checks that a previously granted binding cannot satisfy a different
effect. [Shipping quotes](../ShippingQuote/README.md) explore demand through
read-only helpers.

## From a lookup to an ordered save

[The Bookshop application](../LibraryDesk/Batch.gv) imports the same
[stock library](../LibraryDesk/Shelf.gv) as the single-shelf counter.
An entry can call a read-only helper and use its result in an ordered
operation. The compiler expands those calls and preserves the demand
for each read. An ordinary helper that itself mixes reads and ordered
work is still refused with `GV4003`.

[BatchChecks](BatchChecks.cs) compares the saved plan from source with
the one built from an exact library pin. A repeated shelf needs one
lookup, a local quantity needs none and two stocked shelves cause no
save. Independent reads can both be pending. When both fail, the first
operand wins even when it finishes last. In the serial edit, a failure
of the first operand prevents the second read from starting.

[ReadThenStoreChecks](ReadThenStoreChecks.cs) compares the direct
helper with a one-visit loop and a separately authored activity graph.
The loop spends a visit, so these comparisons allow enough work for
either form. Cancellation while a read is pending suppresses the save.
Cancellation after dispatch can still leave a confirmed write in the
in-memory receiver. A caller needs separate evidence from the receiver
to determine what happened to that write.

The private operand cases contrast calling a helper inside `Recover` with
passing a receipt produced earlier. Direct and imported lambdas must preserve
that distinction across a second local call.

The script also compiles disposable v3 source files with `package --entry
Client.Read` and replays the CLI output. To check an older reader, build the
same project against the earlier checkout first and set `PRIOR_ORDERED_READER`
to the absolute path of that build's `OrderedHelperChecks.dll`, keeping its
runtime files and referenced DLLs alongside it. Only the generated package is
passed to that process. This compatibility check covers the selected HTTP
fixture.
