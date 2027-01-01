# Publish typed tables from Give

[Inventory.gv](Inventory.gv) creates 1,024 warehouse pages of 4,096 bytes each. [Catalog.gv](Catalog.gv) builds a set of sale items and a price map whose values are checked records. Both use a standalone Give v3 source with one namespace and a public `main`. Run these commands from the repository root.

## Read one warehouse

~~~sh
work=$(mktemp -d)
./give check examples/tables/Inventory.gv
pin=$(./give freeze examples/tables/Inventory.gv "$work/stock") || exit
printf '["-1","0"]\n["513","-1"]\n["513","0"]\n["513","4095"]\n["1024","0"]\n' |
    ./give frozen "$work/stock" "$pin" --checked --iteration-limit 0
~~~

The answers are `"1024"`, `"4096"`, `"1"`, `"3"` and a `Bounds` error. The warehouse lookup reads a stored page. No request executes the doubling loop. An invalid bin index passed to `ByteAt` fails with `InvalidValue`.

The initializer calls `StockPage(i)` in ascending order. This build needs 12,288 visits, 16,775,168 work bytes and 4,194,308 output bytes. The latter include the four-byte count. Try `./give check --const-iterations 12287 examples/tables/Inventory.gv` to see the refusal. Compiler budgets are [separate from request limits](../../Experiments/DeveloperPreview/Language.md#required-constants).

## Read a checked price

~~~sh
work=$(mktemp -d)
pin=$(./give freeze examples/tables/Catalog.gv "$work/prices") || exit
printf '["514"]\n["343"]\n["0"]\n["-3"]\n' |
    ./give frozen "$work/prices" "$pin" --iteration-limit 0
~~~

The sale price is `"749"` cents and the regular price is `"774"`. An unknown SKU returns the application's `"-1"`. Input `-3` deliberately bypasses the membership test and reads a missing key. The result is `Bounds`. Both runner modes use the same closed lookup operations.

Change `cents >= 0` in `Valid` to `cents >= 725` and build into another directory. The fourth call to `Offer` fails its contract at index 3. No directory is published. A lower threshold of 724 accepts all the same prices and changes the record producer identity, so the old approval cannot load the rebuilt catalog.

## Choose a declaration

| Private constant | Production per index | Reads |
| --- | --- | --- |
| `FrozenArray A = FreezeArray(n, Item)` | One owned value | `Count(A)`, `A[i]`, `A[^1]` |
| `FrozenSet S = FreezeSet(n, Key)` | One owned scalar | `Count(S)`, `Contains(S, k)` |
| `FrozenMap M = FreezeMap(n, Key, Item)` | Scalar key, then owned value | `Count(M)`, `Contains(M, k)`, `M[k]` |

Write `private const` before each declaration. A closed `int` expression supplies the row count. Each named producer takes one `int`. Values may be owned scalars or concrete records containing other owned values. Every produced field and validator must finish, even for a slot the reader never uses. Type and dependency checks apply to zero-row declarations too. A producer cannot request a provider, read these tables or return a borrowed view. A collection cannot itself be a cell. Imports, host hooks and mixing typed tables with [raw byte pages](README.md) are unsupported in this build.

Set and map entries are sorted by their canonical encoded keys. Equality compares exact encodings, including unnormalized UTF-8. Duplicate keys fail the build. Every result is immutable at the Give boundary. The host detaches returned mutable payloads. A miss or an invalid array position is a recoverable bounds failure. Invalid table structure prevents the reader from starting.

## Transfer and approval

Keep the pin printed by the trusted build separately from the deployment files. It identifies the canonical `query.json`, including the checked reader package, ordered typed slots and table identity. The table lives in `table.gtb`. Its directory digest in `table.sha256` alone cannot authorize a program. A file set containing both `reader.json` and `query.json` is ambiguous and refused. Keep the directory and its parents stable while loading. The commands use a new output directory and publish only after the full build succeeds.

The default source path permits up to 64 slots. Equal kind, producer names and count share one enumeration. Independent producers still run even when they produce equal bytes. Equal encoded windows share storage and count once at query admission. The default per-window limits are 1,048,576 rows and 16 MiB, with totals of 2,097,152 rows and 32 MiB. Table transfer and compile policies apply separately. Allow memory for input data, row indexes, staging and decoded results.

[The checked query API](../../Experiments/Computation/Frozen/Collections/README.md#opt-in-closed-readers) runs on .NET. `--checked` selects the reference evaluator. The other mode uses the prepared runner. [The JavaScript reader](../../Experiments/PipelineJS/Collections.md) validates and reads the data independently. It does not execute the package or establish that the business predicates were checked. Numeric `build-frozen` and `publish-frozen` accept only the byte reader. For a compact indexed lookup in ordinary source, see [FrozenDictionary](../fastid/frozen/README.md).
