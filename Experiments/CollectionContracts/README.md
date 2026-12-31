# Reading a collection in Give

A bill needs one ordered pass. A price check needs one key. Neither consumer needs
to know who owns the data or how to add a row. These examples test the distinction
with ordinary Give functions. A [second implementation](../DictionaryExamples/FrozenTariffs.gv) independently chooses a dense or sparse layout.

## Find and filter rows

| Caller | What to look for | Check |
| --- | --- | --- |
| [Route query](RouteQuery.gv) and [picking](Picking.gv) | Preserve earlier batches, order and duplicates while applying a key and a capacity limit. | [Guarded loops](Guarded.md) |
| [Bay labels](BayLabels.gv) | Point lookup needs no visits. A key lookup scans once and retains the last match. | [Keyed rows](KeyedRows.md) |
| [Departures](Departures.gv) | Store `Lookup<int>[]` and `Lookup<string>[]` directly. Preserve zero waits, missing estimates and blank notices across a pinned library boundary. | [Departures checks](departures.py) |
| [Locker history](LockerLog.gv) and [moves](LockerMoves.gv) | Keep an ordered log of lookups or source and destination pairs. Read at an exact position and handle missing entries. | [Log checks](locker_log.py) |
| [Last reading](LastReading.gv) | Keep the last successful reading when a later poll misses. Both zero and an empty label count as observations. | [Reading checks](last_reading.py) |
| [Station board](StationBoard.gv) | Only the owner can create the journal and read its private arrays. A one-based sequence identifies a match. | [Readings](Readings.md) |
| [Pick list](PickList.gv) | Match the latest label to the latest stock count. Test six inferred column operations separately and together. | [Pick list checks](picks.py) |
| [Transit](Stops.gv) | Read a sequence of stops and apply an update. Only the empty factories need explicit type arguments. | [Transit checks](stops.py) |
| [Shipping](Shipping.gv) | Distinguish a free pickup from an unknown rate and update the stock without changing its earlier value. | [Shipping checks](shipping.py) |
| [Parcel invoice](ParcelInvoice.gv) | Look up each method in a shared price list. In strict mode an unknown method fails the contract. | [Invoice checks](parcel_invoice.py) |
| [Stock desk](StockDesk.gv) | [Reserve stock](Reservations.gv) with the same [private helper](StockSlots.gv) for labels and counts. Missing slots return `missing`. Overbooking fails before the total runs. | [Inventory checks](reservations.py) |
| [Loading fees](LoadingFees.gv) | Build the same price table at compile time or at runtime. Free pickup returns zero. A missing zone returns early. Overflows still fail. | [Fee checks](loading_fees.py) |
| [FastId digits](../../examples/fastid/dictionary/Alphabet.gv) | Omit type arguments on guarded inserts and constant lookups. Each of the eight builds matches the existing package. | [Digit checks](digit_inference.py) |
| [Warehouse stock](WarehouseStock.gv) | A private [inventory and update helper](WarehouseBins.gv) live in a second file of the same namespace. Read the old and revised counts for plain integers and concrete records. | [Stock checks](warehouse.py) |
| [Bin signs](BinSigns.gv) | A separate `found` flag distinguishes a stored blank label or zero stock from a miss. | [Labels](labels.py) |

[LabelBatch.gv](LabelBatch.gv) stores an integer key and one payload per row. Check `Valid<T>` first. Unequal column lengths produce an invalid batch with empty storage. A valid empty batch has no matches. The keys returned by `Keys<T>` are immutable. The last row wins when several rows have the same key.

Build `Experiments/Library`, `Experiments/RequestHost` and `Experiments/RecordRunner` in Release. Then run these checks from the checkout root.

```sh
for check in picks stops; do
    python3 -B "Experiments/CollectionContracts/$check.py" --omit || exit 1
done
for check in guarded keyed readings labels shipping parcel_invoice reservations loading_fees digit_inference warehouse; do
    python3 -B "Experiments/CollectionContracts/$check.py" || exit 1
done
```

## Runnable examples

[Meter.gv](Meter.gv) computes reading i as first + i. It validates nonnegative
parameters. Count and indexing work without walking the range. Counting two
readings starting at 2147483647 succeeds. Reading the second one overflows.

[Zones.gv](Zones.gv) imports the [ordinary dictionary](../../examples/collections/Dictionary.gv).
The insertion order is Z, local, A. A zero price for local is a hit. The lowercase
key a misses. A bill visits aligned keys and values by position, without searching
again for each price. A target of 2 returns `[Z=2]`. A target of 3 returns
`[Z=2][local=0][A=4]`.

Both loops call the same [Charge](Receipts.gv) function. It sees a label, an
amount and the prior receipt fields. It cannot access either collection. The two
loops carry scalar fields and use concrete Give functions. The same library
also supports an imported record local. [Carry.gv](Carry.gv) keeps a single
receipt and calls the ordinary helper on each visit.

```give
var r = Receipt("", 0);
for (var i = 0; i < n; i++) {
    r = Charge(r.lines, r.total, "Z", 2);
}
return r.total;
```

Three visits give a total of 6. The companion entry reads just the lines.
[Transfers](Transfers.gv) stops at a selected prefix and combines nested
loops. [Journal](Journal.gv) accumulates a nested receipt, an array and a
stamp that a validator checks. All three use immutable replacement.
General cursor dispatch and lifetime declarations remain proposals.

Run from the repository root with .NET 10 and Python 3.

```sh
dotnet build Experiments/Library -c Release -m:2 -nr:false
dotnet build Experiments/RequestHost -c Release -m:2 -nr:false
python3 -B Experiments/CollectionContracts/check.py
python3 -B Experiments/CollectionContracts/receipt.py
```

The [check](check.py) packages the sources and runs both checked and prepared
execution. Each case gets its exact iteration allowance. Every positive allowance
also runs one visit short and must fail with IterationLimit and no result.
A visit here is one loop iteration. It says nothing about bytes read or elapsed
time. Counts and meter indexing need zero visits. This particular dictionary
scans one, two or three keys for a hit and all three on a miss. Those counts
belong to the linear implementation. A direct lookup can serve the same answers
with a different work budget.

The checks also reject private field access, an incorrect key or receiver,
use of the index outside its loop and direct foreach over this dictionary.
The last check records a current language limit. Retire it when general traversal
is supported.

The [receipt check](receipt.py) also stores an imported `Receipt` in a
private record. An unused wrapper leaves the scalar entry unchanged. When
the caller constructs the wrapper and reads `r.total`, the retained package
keeps the original owner and its validator. A total of 5 passes a ceiling of
6 and fails a ceiling of 4 with `Contract`. Source and pinned imports agree.
Making the wrapper public or linking the used wrapper as a standalone scalar
still fails with `GV4004`.

## Proposed contract vocabulary

These are proposed operations and laws. Only the linked Give sources are executable.
Use the smallest set needed by the caller.

| Capability | Proposed operation | Promise |
| --- | --- | --- |
| Read access | Permit the selected observations | No mutation right. Stability, ownership, replay and storage layout each need a separate guarantee. |
| Counted | Count() → int | Exact nonnegative size of this view. Counting consumes no items. |
| Indexed of T | ReadAt(i) → T | Zero-based ordered positions. For a counted view, exactly 0 through Count() − 1 are valid. Invalid positions fail before computing a value. |
| Lookup of K, V | TryGet(key) → Hit(V) or Miss | One logical probe with declared key equality. Zero is a value. A fault is distinct from a miss. |
| Enumerable of T | Open() → cursor, Next() → Item(T) or End | One forward pass. Neither random access, count nor a second pass is required. |

The hit payload may be a record. GetOr can derive from TryGet by demanding its
fallback only on Miss. Membership can discard the hit payload. A lookup alone
promises no key order and needs no exposed position. A map may separately offer
enumeration of key/value pairs. It must name the order when a consumer depends
on it. The zone example promises insertion order, even when that differs from
key order. Meter order is increasing index. For the same stable view, counted
enumeration yields exactly Count() items and indexed enumeration agrees at every
position. None of these laws fixes a storage representation or complexity bound.

## Proposed cursor lifetime

1. Evaluate the source once. Open one traversal within its owner's lifetime.
   Start before the first item. An empty source returns End on its first Next
   and never enters the body.
2. A successful Next supplies exactly one item. A borrowed item is valid through
   that body and expires at the next advance or close, whichever comes first.
   An escaping value must be owned. A deferred field, validator or closure may
   still borrow even when its result type is scalar.
3. A consumer may stop after any prefix, including zero. Do not fetch the next
   item, perform another lookup or demand a fault in the suffix. Both bills
   include the item that reaches the target. A nonpositive target returns an
   empty receipt without opening a traversal.
4. End is terminal. Close once on exhaustion, break, return, failure or cancellation.
   No use after close or concurrent advance. A fresh traversal needs a replayable
   source. Failure propagates without publishing a partial bill.

Current examples use owned values and lexical loop indices. The quota probes
demonstrate prefix demand and the index scope check demonstrates lexical scope.
Borrow checking, close on cancellation and one-shot cursor enforcement remain
design requirements. No disposable cursor or lifetime system is simulated here.
