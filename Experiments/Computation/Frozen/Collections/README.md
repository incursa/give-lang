# Typed frozen collections

[Build Inventory and Catalog](../../../../examples/tables/Typed.md) with `give freeze` and run them with `give frozen`. The API below also accepts independently authored models.

`Monad.Computation.Frozen` stores one array, set or map in a [GIVETB01 window](../README.md).
The reader accepts an independently approved schema and reference. It checks the complete window, including dormant values, before publishing an immutable index. There is no host deserializer, type activation, implicit normalization or registered language profile.

## Build and read

```csharp
var id = FrozenShape.Scalar("int");
var text = FrozenShape.Scalar("text");
var schema = FrozenCollectionSchema.Map(id, text);
using var frame = new MemoryStream();
var index = FrozenCollection.Create(frame, schema, [new(20, "east"), new(10, "west")]);
var approved = index.ReferenceAt(0);
frame.Position = 0;
var table = FrozenTable.Load(frame, index.Pin, new FrozenTableLimits());
table.Index.ValidateBindings([approved]);
var names = FrozenCollection.Open(table, 0, approved, schema);
if (names.TryGet(10, out var name)) Console.WriteLine((string)name);
```

This example trusts its own build. Across deployments authenticate the table pin, ordered references and schema separately from the incoming frame. Validate every binding and open every expected collection before admitting requests. A valid checksum alone grants no authority. The writer needs a fresh private destination. Discard partial output on failure.

Use `FrozenCollectionSchema.Array(element)` or `Set(key)` with one argument per `FrozenItem`. Arrays preserve position and duplicates. Sets and maps reject duplicate keys and store strictly increasing unsigned lexicographic **encoded** key bytes, including length prefixes. This deterministic order has no numeric or linguistic significance. `At(i)` returns the array element, set member or map value. `KeyAt(i)`, `Contains(key)` and binary-search `TryGet(key, out value)` apply to sets and maps. Misses return false. Wrong types fail even on empty collections.

## Records and predicates

`FrozenShape.Record(checkedPackage, "Pricing.Build")` derives a shape from an exported record result. Use `price.Field("amount").Row(375, "USD")` for a nested value and `price.Row(amount, code, tags)` in declared order. A `FrozenRow` exposes owned fields by exact name, for example `((FrozenRow)row["amount"])["cents"]`. Bytes and lines are copied on capture and detached on access. Use Give's exact CLR scalar types including `Rune` and `Bit`.

A row is structural data. There is **no certificate of user predicates**. No public API imports or emits a trusted published record. Reconstruct through a checked constructor before relying on application invariants. The checks exercise this distinction with a negative price and both entry runners. A changed validator in the retained package changes the identity even when the layout stays fixed. A rule outside that package needs its own approval. The identity does not establish authorship.

## GIVECOL1 window

* Eight ASCII bytes `GIVECOL1`, 32 raw collection type ID bytes, a nonnegative little-endian signed int32 count, then exactly that many entries. A map entry concatenates its key and value. No offsets, per-item types, padding or trailing data.
* Fixed-width integers use little-endian bytes at their declared width, signed in two's complement. A bit or boolean is one byte 0 or 1. A char is an int32 Unicode scalar. Text, bytes and lines have an int32 byte length followed by strict UTF-8, raw octets or the existing `LineConstants` encoding. Records concatenate fields recursively in descriptor order.
* Define H as SHA-256 over UTF-8 components joined by one NUL, with no BOM. The first component is always `give.frozen.type.v1`. Scalar and record shape IDs append `owned-tree-le.v1`, scope and exact port. Scope is `scalar` or `package.` followed by lowercase hexadecimal SHA-256 of `EntryPackage.Write()`. Nested ports inherit the owner suffix. Collection IDs append `collection-le.v1`, kind (`Array`, `Set`, `Map`), element or key shape ID in lowercase hex and map value shape ID in lowercase hex. The final component is empty for arrays and sets, so their input ends in NUL.
* Limits are 1,048,576 entries, 64 MiB per window (default 16 MiB), 4 MiB per encoded element, key or value, 1 MiB per variable leaf payload and 65,536 lines. Existing record and table limits also apply. A collection cannot itself be an element in this version.
* Opening scans every row on the authenticated bytes. A complete window shares its immutable blob. A proper slice copies just the checked window so a retained collection cannot keep unrelated bytes alive. Fixed-width rows use a stride. A variable-width leaf anywhere in a key or value requires two int32 offsets per row. Sorting at build time uses an additional buffer and row metadata. Limits bound logical sizes, excluding process overhead and simultaneous copies. Cancellation is cooperative at row, leaf, sort comparison and transfer boundaries. It cannot interrupt blocked enumeration or I/O. Individual indexed reads decode bounded values synchronously.

## Opt-in closed readers

`FrozenQuery.Create(package, schemas, index)` binds one checked entry to every slot in a GIVETB01 index. Keep the SHA-256 pin of its canonical `Write()` bytes in independent deployment policy. For an already loaded table, use

```csharp
var query = FrozenQuery.Read(canonical, table.Index);
var slots = query.Open(table, approvedQueryPin, collectionLimits, cancellation);
```

`Read` checks the model. `Open` checks approval, table identity and every unique window before returning any slots. Never take the approved pin from the incoming query. Equal references reuse one object within this open. Other overlaps are invalid. Table transfer and per-collection admission limits remain separate. Use `Validate(table, pin)` for a structural pass without building indexes or applying a deployment's limits. `Open` authenticates the supplied bindings, checks every distinct header and the aggregate budget before decoding values, then builds one index per distinct window. Default totals are 2,097,152 rows and 32 MiB of encoded windows including headers. Set `FrozenCollectionLimits.TotalCount` and `TotalBytes` separately from per-window `Count` and `Bytes`. These totals measure logical content. A host also needs space for the resident table, indexes and decoded values.

The canonical UTF-8 JSON object contains `schema` (`give.collections.v1`), `table` (index pin), ordered `slots`, and the original canonical `package` object, in that order. Each slot carries `id`, `typeId`, `kind`, `item` and, for maps, `value`. Each shape has a `port`. Record shapes also have a `producer` digest from the checked producer package. The builder is absent. Repeated nominal names within a producer and owner must agree, including nested occurrences. The digest distinguishes schemas without granting predicate evidence. Exact re-encoding is required. The envelope limit is 48 MiB including the existing package limit of 16 MiB.

The sole export takes owned scalars and returns a scalar or declared record. All definitions, even dormant ones, must be pure, with no libraries, resource claims or external ports. Only exact internal `host.Tables.C0`-style names are eligible, with zero-based decimal slots. `Count()` returns int. Set and map `Contains(key)` return bool. Array and map `Get` accept an int index or scalar key, respectively. A record requires an exact scalar leaf path such as `Get.amount.cents`. A runner must bind only to the opened slots, report Bounds for missing or invalid lookups and enforce consumer validators. Use [FrozenQueryRunner](../../../MapExecution/FrozenQueryRunner.cs) for execution. Its private lookup implementation reads the approved windows. A missing key or bad index signals `Bounds` and can be handled by Give recovery. A regular callback with the same name keeps its host failure behavior. The optional `callLimit` applies separately to each request and is shared across helpers and lookups. Pass a separate iteration policy to `Run` or `RunChecked`.

```csharp
var reader = new FrozenQueryRunner(query, table, approvedQueryPin,
    new FrozenCollectionLimits { TotalCount = 200_000 }, cancellation, callLimit: 64);
object result = reader.RunChecked(inputs, cancellation);
```

See [multiple collections in one frame](Many.md) and [the independent JavaScript window reader](../../../PipelineJS/Collections.md). The JS reader exposes typed data. The executable query API above runs on .NET.

## Checks

[Storage checks](../../../CollectionStorageChecks/Program.cs) exercise full and sliced windows, fixed and variable nested layouts, canonical keys, mutation of host inputs and outputs, and index-only builds across chunk boundaries. Run with `dotnet run --project Experiments/CollectionStorageChecks -c Release`. See [construction and storage costs](Many.md#storage-examples).

From the checkout root with .NET 10 run

```sh
dotnet build Experiments/FrozenCollectionChecks -c Release -m:2 -nr:false --artifacts-path tmp/collections -p:NuGetAudit=false
dotnet tmp/collections/bin/FrozenCollectionChecks/release/FrozenCollectionChecks.dll
```

[The suite](../../../FrozenCollectionChecks/Program.cs) includes all owned scalar domains, checked nested pricing layouts, alias changes, same-shape owners, validator changes, policy refusals, cancellation and malformed windows repacked under valid outer pins. The 600,000-element integer array has independently derived type and table vectors.

[The producer example](../../../FrozenCollectionChecks/ProduceChecks.cs) runs Give functions through the checked evaluator, then a .NET harness enumerates their results and constructs the reader. The [source checks](../../../FrozenCollectionChecks/SourceChecks.cs) use `DataCompiler.FreezeCollections` directly. `FrozenProducer.Create` closes the checked package over an index, while `FrozenCollection.CreateQueryTable` checks both table and query budgets before writing. `CreateMany` remains available for frames outside the query policy.

[Query checks](../../../FrozenCollectionChecks/QueryChecks.cs) exercise detached snapshots, repeated and overlapping slots, nested schema conflicts, dormant payloads and forbidden dependencies under freshly rebuilt packages.
