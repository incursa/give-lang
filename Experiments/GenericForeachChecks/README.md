# Generic array foreach checks

Run this focused check with .NET 10 and an empty package feed.

```sh
work=$(mktemp -d)
mkdir "$work/feed"
DOTNET_PROCESSOR_COUNT=2 dotnet build Experiments/GenericForeachChecks -c Release -m:2 -nr:false \
  --source "$work/feed" -p:NuGetAudit=false --artifacts-path "$work/build"
DOTNET_PROCESSOR_COUNT=2 dotnet "$work/build/bin/GenericForeachChecks/release/GenericForeachChecks.dll"
```

## Iterate a stable value

A helper with one type parameter can use a stable expression of type
`T[]` as the source. For example, `xs`, `((xs))`, `series.values` and
`Copy<T>((series).values)` all supply the array type. A generic helper can
return a new snapshot. The caller evaluates that source once, including
when the loop only needs its first item.

You can give the source an immutable `var` or `T[]` alias before or
after the accumulator. Each initializer sees only earlier bindings.
The loop body can declare and update locals. Only one mutable binding from
outside the loop can carry state between visits. Neither the source expression
nor its alias initializer can read that changing binding, even under
parentheses, in a field or as an argument to a nested call. The item can
use `T` or `var`. An early return needs a separate empty-array fallback.
The compiler checks the item annotation in the open body and infers the
closed item type from the array during specialization. The item and any
body locals leave scope at the end of the loop.

[Projection checks](GenericProjectionChecks.cs) call `Head` on a two-item
array. Two nested calls to `Copy` use four visits to construct their
results, then `Head` needs one. A four-visit allowance must fail. The tests
check scalar and retained execution from editable and pinned declarations.
Legacy bare parameters and aliases still select the list profile. A field
or a computed source uses the projection profile when a newer source
feature is absent.

```text
public T Last<T>(T[] xs, T seed) {
    T result = seed;
    T[] alias = xs;
    foreach (T item in alias) { result = item; }
    return result;
}

public T[] Copy<T>(T[] xs) {
    T[] result = T[]();
    foreach (var item in xs) { result = Append(result, item); }
    return result;
}
```

## Search by equality

Use a counted loop to return at the first match. These [library checks](InventoryChecks.UnaryEquality.cs) use the same source and reopened module pins.

```give
namespace Rules;
public bool Matches<T>(T a, T b) { return a == b; }
public bool Contains<T>(T[] items, T key) {
    for (var i = 0; i < Count(items); i++) {
        if (Matches<T>(items[i], key)) { return true; }
    }
    return false;
}
```

In a separate caller, import `Rules` and the existing [typed locations](../../examples/collections/inventory/bins/typed/Locations.gv) library.

```give
namespace Stock;
import Rules;
import Locations;

public int main(int n) {
    return if (Contains(Append(Append(BinId[](), BinId(7)), BinId(9)), BinId(n))) { 1 } else { 0 };
}
```

Input `7` finds a match in one visit. Input `9` takes two visits, and `8` returns zero after both. At `n = 0` the key fails validation on the first comparison. An empty `BinId[]()` returns false without validating the unused key. Equality still has to be available at compile time. Two `ShelfId` values lack the owner's [equality declaration](../DeveloperPreview/Language.md#record-equality), so `Contains` rejects them even when the array is empty.

Module profiles stay unchanged. A standalone `Matches<T>` uses v12. The counted search uses v19. Previously valid pins retain their bytes, including the v15 two-parameter comparison. Older compilers recheck source when opening a module and reject these new one-parameter comparisons. The earlier reader rejected `Matches<T>` at its declaration (`GV2085`) and a direct `items[i] == key` in the search body at its expression (`GV2082`).

## Collections with private storage and guarded updates

A unary generic record can keep its keys and its values in separate arrays. Mark a field `private` to restrict reads to the owner. When any field is private, a consumer builds a value through the owner's public functions. A consumer can still read public fields. The same checks apply to an uncalled helper and to a client compiled against a pinned library. GV2090 identifies a field or direct construction that crosses this boundary.

One type parameter still describes the payload. Alongside `T` and `T[]`, a unary record may use an `int` position, `int[]` keys or a `bool` presence flag. A helper may accept or return `int[]`. The [bin labels](../CollectionContracts/LabelBatch.gv) lookup returns both `found` and a value. Check `found` before using the value. A matching row can contain zero or an empty string, and a later row with the same key takes priority. Check the batch's validity separately if unequal key and value counts must be distinguished from an empty batch.

An open helper can now guard one accumulator assignment inside `foreach`. Both sides of an optional `else` must assign that same accumulator. Use one `int` or `bool` condition and one update per branch. A false condition with no alternative keeps the previous value. A branch that is skipped cannot trigger a failing read in its update. Filtering still visits each source element, including those that do not change the result. Returning early is a separate loop shape.

The source may be an array parameter, an array field of the parameter or a single helper applied to a parameter. An immutable alias of that source works too. Check the concrete [batch selection](../CollectionContracts/SelectBatch.gv) and [station readings](../CollectionContracts/Readings.gv) examples for the supported forms. General predicates over an unknown `T`, nested branch trees and arbitrary multiple-statement helper bodies remain outside this profile.

These collection features select Give module v29 for a self-contained source and v30 when it depends on pinned modules. Source bundles with these features use v31. An uncalled declaration can still require the new profile. Replay checks the syntax and permissions from the supplied source and pinned dependencies. GV2126 rejects a mismatched module label. Earlier valid declarations retain their prior versions.

## Store an imported unit

The [inventory](../../examples/collections/inventory/README.md) combines
the existing `Page<T>` library with a separately pinned `Length` library.
[Executable checks](InventoryChecks.cs) compare the original and specialized
packages with saved cases, including the slot where conversion overflows.
[Constructor checks](InventoryChecks.Validators.cs) compare a private
`Offcut` with an all-local reference under guard, recovery, serial demand
and constant evaluation. [Boundary checks](InventoryChecks.Boundaries.cs)
exercise same-named records from different units, aliases, private helpers,
missing values and stale inference after edits. This is a retained scalar
entry. See the [scope limits](../GenericScopeChecks/README.md).

[Array checks](InventoryChecks.Arrays.cs) load [nine cuts](../../examples/collections/inventory/grow/README.md)
into private storage. Column types come from the declaring library.
Each append owes its constructor checks, even if the caller asks only
for the length. A field selection can still skip another field that
would fail. Direct indexing and `Series.Read` differ at a missing slot.

[Array module checks](InventoryChecks.ArrayModules.cs) require the new
v38 library for the growing stock and its dependent library. They also
verify the original v37 bytes for a caller that uses only integers in
the template. The application can still run from a v17 entry package.

[Bin checks](InventoryChecks.Bins.cs) use the [numbered rack](../../examples/collections/inventory/bins/README.md).
A lookup must check the nominal bin identifier even for an empty rack.
A present zero skips a failing fallback. A valid miss demands it. The checks
also distinguish an unguarded empty lookup, a stricter owner validator, a
replacement, a same-shaped shelf identifier and the first use of equality.

[Typed bin checks](InventoryChecks.TypedBins.cs) run the same desk and a position
query with `Dictionary<BinId, Inches>`. Source and pin plans must agree, preserve
the key owner, reject stale pins and keep validation through specialization.
[Equality checks](InventoryChecks.Equality.cs) compare direct and generic calls,
wrong identities, malformed declarations, first faults and skipped operands.
The [lesson](../../examples/collections/inventory/bins/typed/README.md) keeps
the original unmarked identifier as a separate compatibility control.

[Ordinal checks](InventoryChecks.Ordinals.cs) bind an explicit integer cast
through a second generic argument, reject narrowing and stale owners, and
compare signed extremes on the [typed frozen rack](../../examples/collections/inventory/bins/typed/frozen/README.md).
Both the numeric and record versions run the supplier and order controls.

[Frozen bin checks](InventoryChecks.FrozenBins.cs) keep the same desk and
[seven cuts](../../examples/collections/inventory/bins/README.md#index-a-seven-bin-rack)
before and after indexing. Check the actual key, value and offset columns
and the number of loop visits at the query. A gap in a dense range takes
zero visits. Eight keys starting at slot 16 occupy that slot and slots 0
through 6. A ninth key starting there needs nine visits to find the gap.
A replacement keeps the original order and index. The corrected query
pays for both the replacement lookup and the requested bin.

[Supplier checks](InventoryChecks.Supplier.cs) count callbacks for the
[desk with a local supplier](../../examples/collections/inventory/bins/supply/README.md).
Bin 2 needs one read before delivery and none when it contains a zero.
Check both versions after specialization and reload. A held callback must
drain after cancellation. A provider failure must preserve its exception and
leave the next request usable. A helper declaration in another file cannot
turn the storage library into a host or revive an old grant.

[Two-bin orders](InventoryChecks.Order.cs) use the
[ordinary quote helper](../../examples/collections/inventory/bins/supply/order/Order.gv).
A callback may wait while another one runs. The test releases them in each
order and waits for the first settlement in the runtime log before releasing
the second. Reversing the replies leaves the primary failure unchanged.
Swapping the operands changes it. Separate serial assignments suppress the
second read on failure. A single serial statement can still request both.
The cases also cover a skipped failure, repeated and shared reads, a limit
of one pending call and cancellation through cleanup.

[Module checks](InventoryChecks.Modules.cs) exercise the [four pins](../../examples/collections/inventory/reuse/README.md).
They cover source and partial or full sealing, stale and mismatched revisions,
a dormant field, the declaring validator and an identity helper whose
executable still uses v3. The shared dependency check loads the inventory
and a separately authorized pricing library under one build budget. Both
import the same `Length`. Only the pricing application needs a read grant.

## Return a collection

With a stored array, a loop can rebuild the collection in one pass.
The [source checks](../ExpressionChecks/projected_foreach.py) use this
shape with both source and sealed libraries.

```give
public record Series<T> { T[] values; }

public Series<T> Copy<T>(Series<T> xs) {
    T[] copy = T[]();
    foreach (T item in xs.values) {
        copy = Append(copy, item);
    }
    return Series<T>(copy);
}
```

The final expression must mention the accumulator. It may project a
field, index the result, construct a record or choose a branch. The
loop item is out of scope. Both arms of a conditional must type-check.
Selecting a branch that does not need the accumulator can skip every
visit. Reading the result twice shares one traversal. The
[return checks](GenericReturnChecks.cs) exercise both conditional
expressions and terminal `if` statements with two returning arms.

A private helper can live in another file in the same namespace.
[Inventory](../CollectionContracts/Reservations.gv) omits the type arguments
on `AtOr` and `Edit`. The [cross-file checks](PeerInferenceChecks.cs) use both
file orders and change or remove the helper after a successful build. Each
call needs enough input information to determine its type independently.
[Readings](../../examples/collections/readings/README.md) uses a public
import in the signature and keeps a private record at the call site.
A private record template on either side of a helper signature restricts
its use to the declaring file. A call across that boundary fails with
`GV2084` even when its result goes straight to another helper.

Use the [module format table](../LanguageChecks/Modules.md#pin-an-imported-library)
to distinguish ordinary loops, computed returns and cross-file helpers.
A projected loop or computed return requires at least `give.bundle.v30`. These features require no new runtime operation.

The item has abstract type `T` before any call supplies a layout. An `int`
counter may use addition. Arithmetic on an unconstrained `T`, item mutation,
callback capture, nested loops and a missing fallback are rejected, including
in unused declarations. Existing array ownership, visibility, record layout
and iteration limits still apply after specialization.

The checks run the private form through scalar and retained execution.
Public templates work through source and pinned packages and through
standalone links with pinned modules. Checked and guided execution must agree on values, bounds failures,
empty arrays, early exit and visit quotas. Additional cases cover typed
local annotations across specializations, incremental imports, shadowed
names, helper forwarding and prior module bytes.

## Share a private array within a namespace

The [warehouse](../CollectionContracts/WarehouseStock.gv) reads a private
array constant and calls an update helper in [another file](../CollectionContracts/WarehouseBins.gv).
The update creates a new value. The first snapshot remains available. An
array of owned scalars or ordinary records can appear in a private
parameter, result or constant in this namespace. Public and internal array
ports still fail with `GV4011`. Applied private record templates remain
subject to their file boundary.

`First(Make())` can infer `int` from a sibling declaration of `int[] Make()`.
The compiler uses the declared result and never runs the helper for type
information. [Array checks](PeerArrayChecks.cs) and [argument checks](../ExpressionChecks/PeerValueInferenceChecks.cs)
exercise a moved file, changed signatures, imported name collisions,
old explicit pins and reloaded inferred calls.

## Store a record in a field

[Stock history](../CollectionContracts/StockHistory.gv) stores `Lookup<int>`
and `Lookup<string>` on a concrete snapshot and appends snapshots to an array.
[Bin cards](../CollectionContracts/BinCard.gv) use the same library twice
through a generic field. Forward the arguments in order, as in
`Envelope<K,V>` containing `Slot<K,V>`. A forward declaration works.
A unary declaration can instead bind one position of the inner pair to
`int`, `bool` or `text`. The [platform directory](../CollectionContracts/Platforms.gv)
uses `Dictionary<string,V>`. The [fixed argument checks](FixedArgumentChecks.cs)
also cover `Dictionary<K,int>`. The open checker validates requirements on the
fixed slot at the declaration and carries the other slot's requirements to
the caller. A record payload can therefore accompany a text key even though
the same unmarked record would fail an equality check in the key position.

The compiler rejects cycles and checks depth and leaf limits even when a
template has no users. It also checks the concrete layout at specialization.

[Closed](NestedFieldChecks.cs) and [open](OpenNestedFieldChecks.cs) checks
exercise owner-only access, dormant signatures, pinned dependencies, and
constructor and helper argument errors. A record containing an application
of a file-private template remains local to that file through every layer
of fields and arrays. An imported public template keeps its own private
representation even when the consuming namespace shares its wrapper.

The [departure board](../CollectionContracts/Departures.gv) uses
`Lookup<int>[]` directly as a private column. Write `Lookup<int>[]()`
to construct the empty array. Its elements need a finite layout with
owned leaves. A [bucket](../../examples/collections/buckets/README.md)
can itself own an array. The compiler checks recursion, type parameters
and resource bounds at the declaration, then checks column ownership
and widths for each closed type. A cyclic record layout remains invalid.
A record type used only in an unstored argument still contributes to the
file boundary. The [checks](../CollectionContracts/departures.py) compare
the direct column with a wrapper record and verify the historical pins.

The same element can depend on a type parameter. [LockerLog](../CollectionContracts/LockerLog.gv)
stores `Lookup<T>[]` behind a private field. [LockerMoves](../CollectionContracts/LockerMoves.gv)
keeps the two components of `Mapping<K,V>[]` in declaration order even when both
are integers. A helper can accept or return the array, initialize it with
`Lookup<T>[]()` and read an element in a loop. [LastReading](../CollectionContracts/LastReading.gv)
uses a guarded update to skip missing observations. A present zero or blank wins.
Use `var` for the loop variable. [Open product array checks](OpenProductArrayChecks.cs)
verify construction inside a lifted loop, early return, visit limits, owner-only
access and unchanged images for loops that already created `T[]`.

A nested field in a module's own source selects `give.module.v33` or
`give.module.v34` with pinned dependencies. A nested field in a source
bundle selects `give.bundle.v33`. The same versions cover a fixed pair slot
or a text port in a unary helper, and explicit record arrays even in
an unused signature or constructor. A helper that already built `T[]`
keeps its prior profile when specialized with a record argument.
The module versions also admit private two-parameter declarations and
[private scalar-only layouts](PrivateRecordModuleChecks.cs) in a namespace.
Earlier array and dependent module pins keep their existing versions.
The [tariff](../CollectionContracts/Tariff.gv) forwards both parameters to
the dictionary library, then passes the nested field to inferred calls. [Archive checks](../ExpressionChecks/nested_sources.py)
rebuild the archives with changed labels and recomputed hashes. The reader
rejects a mismatched source version with `GV2128` before binding the module.
Malformed dependency lists can fail earlier.

Run these commands from the root after building Library, RequestHost and
RecordRunner in Release.

```sh
python3 -B Experiments/ExpressionChecks/nested_sources.py
python3 -B Experiments/CollectionContracts/platforms.py
python3 -B Experiments/CollectionContracts/stock_history.py
python3 -B Experiments/CollectionContracts/bin_card.py
python3 -B Experiments/CollectionContracts/tariff.py
```

## Link through a wrapper

[Alphabet.gv](../../examples/fastid/array/Alphabet.gv) uses [Series.gv](../ArrayExamples/Series.gv) to build its character table. The decoder needs just one import. Run this from the repository root after building the [Give tools](../DeveloperPreview/README.md).

```sh
d=$(mktemp -d)
cp Experiments/ArrayExamples/Series.gv examples/fastid/array/Alphabet.gv "$d/"
for f in Series.gv Alphabet.gv Decoder.gv; do
    printf '{"schema":"give.project.v3","source":"%s"}\n' "$f" >"$d/$f.json"
done
cat >"$d/Decoder.gv" <<'GIVE'
namespace Decoder;
import Incursa.FastDigits;
public int main(char c) { return Digit(c); }
GIVE
./give pack Collections "$d/Series.gv" >"$d/series.json"
series=$(shasum -a 256 "$d/series.json" | cut -d ' ' -f 1)
./give pack --module "$d/series.json" "$series" Incursa.FastDigits "$d/Alphabet.gv" >"$d/digits.json"
digits=$(shasum -a 256 "$d/digits.json" | cut -d ' ' -f 1)
./give link --module "$d/series.json" "$series" "$d/digits.json" "$digits" "$d/Decoder.gv" >"$d/decoder.json"
printf Z | ./give run-plan "$d/decoder.json" -
```

The JSON result is `"31"`. Replacing the Series artifact and its command-line digest still fails while the packed decoder library refers to the original digest. Repack the wrapper to adopt a new dependency. Importing the wrapper alone does not make `Start<int>()` available in the caller. A separately imported provider of an ordinary record can return that record to its accessor. To use the resulting value as an element, project the owned scalar first.

[The real library check](../TypesBcl/ArrayDomainProbes/fastdigits.py) covers the original and edited sources. [The linker checks](TemplatePartnerChecks.cs) also exercise coincident type names, a private record used inside a wrapper and the same direct argument supplied by an unrelated namespace.
