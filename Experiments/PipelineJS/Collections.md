# Reading GIVECOL1 in JavaScript

Load [frozen.js](frozen.js) and then [collections.js](collections.js) in a Web Crypto environment. Use an independently approved table pin, ordered references and ordered schemas. Each reference has `id` and `typeId` as lowercase SHA-256 hex. Never obtain approvals from the incoming frame.

```js
const [rates, labels] = await GiveCollections.load(frame, approvedPin, approvedRefs, [
    {kind:"Map", item:{port:"int"}, value:{port:"uint"}},
    {kind:"Array", item:{port:"text"}}
], {totalCount:10000, totalBytes:1 << 20});

const rate = rates.tryGet(256n);
if (rate !== null && labels.count) console.log(labels.at(0), rate);
```

`frame` is a Uint8Array. Allow the asynchronous load to finish before reusing its storage. The reader verifies the table with `GiveFrozen.load`, derives type identities from the declared shapes and checks the headers, overlaps and budgets before building any row index. It validates every key and value, including unused slots. The frozen result follows slot order. Exact aliases share a handle. Other overlaps fail. After loading, changing the original bytes or returned data cannot affect subsequent reads.

Each handle exposes `kind`, `typeId`, `count` and `at(i)`. Positions are zero-based JS numbers. Invalid positions throw RangeError with `code === 3n`. Arrays retain duplicates and order. Sets and maps support `keyAt(i)`, `contains(key)` and `tryGet(key)`. A miss returns null from `tryGet`. Keys must match the declared shape even on an empty collection. Sets return the key itself and maps return the associated value. Keys increase strictly in unsigned lexicographic order of their encoded bytes, including little-endian length prefixes.

## Shapes and values

Use `{kind:"Set", item:shape}` or `{kind:"Array", item:shape}`. Maps also require a `value` shape. Scalar shapes contain only `port`.

| Port | JavaScript value |
| --- | --- |
| int, long, uint, ulong, short, ushort, byte, sbyte, bit | bigint within the declared range |
| bool | boolean |
| char | string containing exactly one Unicode scalar |
| text | string with exact Unicode content |
| bytes | Uint8Array |
| lines | array of strings |

A record shape includes the exact port and the lowercase SHA-256 of the checked producer's `EntryPackage.Write()` bytes. For example, `{port:"record.Money.cents.int.currency.text@unit.Pricing", producer:approvedDigest}` describes a value with those same properties and `fields:{cents:375n,currency:"USD"}`. Nested records inherit the owner and producer. The reader checks field order against the declared layout and rejects conflicting layouts within a producer and owner. Outputs are detached, including nested records, bytes and lines. A producer digest identifies a shape. Run checked constructors before relying on user predicates. This library reads structural data only and does not execute queries. Standalone keyed collections can use record keys. Closed Give queries require scalar keys.

## Admission and verification

The optional policy accepts nonnegative safe integers. Each window defaults to `count:1 << 20` and `bytes:16 << 20`. Distinct windows together default to `totalCount:2 << 20` and `totalBytes:32 << 20`. Byte counts include each 44-byte header. Policy failures throw `GiveFrozen.LimitError`. Pass transport limits under `table` separately. The table's referenced byte budget includes aliases. Cap incoming transfers before allocating a frame. Logical budgets exclude copies, row offsets and process overhead.

The [format limits](../Computation/Frozen/Collections/README.md) still apply, including 1,048,576 rows and 64 MiB per window, 4 MiB per encoded key or value, 1 MiB per variable payload and 65,536 lines. A well-formed scalar text or lines key within the source limits that exceeds the storage encoding limit always misses.

Run `node Experiments/PipelineJS/collections-check.cjs` from the checkout root. The test independently builds frames, pins and adversarial cases. An optional directory argument supplies matching .NET `FrozenCollection.CreateMany` outputs named `numbers.gtb`, `seeds.gtb`, `prices.gtb` and `all.gtb` for the vectors in the test. The check requires byte-for-byte agreement before opening those files with independently derived approvals.
