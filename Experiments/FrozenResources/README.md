# Large frozen resources, advisory prototype

The [canonical manifest follow-up](Manifest.md) adds a separate opt-in codec on top of this storage layer.

This standalone .NET 10 experiment consumes already evaluated, deeply immutable values. It changes no Give syntax, compiler, runtime, reader or model tag. The examples are a dense integer table and a record array. The store knows only byte lengths, digests and bounded windows. A typed evaluator would choose the representation and perform all validation before handing off a mandatory result.

## Reproduce

From the archive root, run the following command. The test uses a 512 MiB managed heap ceiling, creates one temporary file, deletes it on close and writes one JSON result. It makes no timing measurements.

```sh
DOTNET_GCHeapHardLimit=20000000 dotnet run --project Experiments/FrozenResources -c Release -p:NuGetAudit=false
```

## Ownership and integrity

1. Call `FrozenStore.Freeze` once with borrowed inputs and an ordered list of occurrences. Each occurrence selects a source number, byte offset and byte length. Freeze checks input and reference budgets, compares equal digests by exact bytes, and privately copies each distinct payload once in first-occurrence order. The original buffers can then be changed or released. The caller must keep inputs stable during the call.
2. `ExportIndex()` supplies a detached manifest for a checked program. `WritePayload` emits just the concatenated unique payloads in manifest order. This lower-level index stays in memory. The follow-up codec has its own commitment and ordering. The index commitment starts with the UTF-8 domain string `FrozenResources/experiment/1`. It covers the blob count, each length and raw 32-byte SHA-256, then the window count and each resource number, offset and length. All numbers are signed little-endian 64-bit integers. The commitment is lowercase hexadecimal SHA-256.
3. `Load` requires an independently trusted commitment. It checks all descriptors and windows, including unused runtime branches, before touching the payload. It requires an exact stream extent and validates each digest against privately owned bytes before returning a store. Short reads, cancellation, altered data and trailing bytes fail closed. Each stream sees only a 64 KiB transfer buffer. A stream retaining an array cannot mutate the store. A non-seekable source should supply one bounded frame with EOF. Cancellation is cooperative between chunks and cannot interrupt a blocked synchronous stream read.
4. Resolve a checked occurrence to a small struct. Slice and element operations check offset and extent by subtraction or division before arithmetic. Subviews cannot widen their granted range. Repeated or concurrent access touches the same backing array. Individual reads and explicit bounded copies expose no mutable storage. Views keep their backing blob alive even after the store leaves scope. The host should account for any views retained past a request.

A digest supplied by the same sender as the bytes provides no independent approval. The checked program or deployment must bind the commitment to the resource occurrences, concrete types, byte order, record layout, presence encoding, comparer semantics and policy for access. Identical storage never merges occurrence guards, source locations, failure handling or effects. The evaluator must reject invalid or effectful initialization, including a failing field in a published record, before pruning unreachable storage. This layer cannot establish any of those facts from bytes.

## Policy and evidence

| Limit | Default | Scope |
|---|---:|---|
| ResourceBytes | 16 MiB | One contiguous array |
| StoredBytes | 32 MiB | Sum of distinct payload lengths |
| ReferencedBytes | 256 MiB | Sum of every window length including overlaps and duplicates |
| BuilderInputBytes | 64 MiB | All borrowed input bytes before deduplication |
| Resources | 1,024 | Input count at build, unique descriptors at load |
| References | 65,536 | Occurrences including zero-length windows |

These are independent host policies for one store. No policy raises a current Give limit. A host running several deployments must budget their sum, including active old views. Buffer lengths are bounded by the CLR array limit. The store loads all admitted bytes eagerly. Peak memory also depends on borrowed sources, simultaneous build and runtime stores, metadata and outputs. A selected small view can retain a large resource. Use a deliberate copy for long-lived small results when that is cheaper.

The test freezes a 4 MiB table and 16 MiB of 16-byte records, plus an independently allocated duplicate table. Thirteen references account for 159,383,568 logical bytes. The emitted payload and resident backing arrays total 20,971,520 bytes. The first Release run allocated 21,039,096 managed bytes on the admitting thread. After warmup the same thread allocated zero bytes across 1,048,576 simulated requests, visiting every row once. Four parallel partitions checked 65,536 more requests. Allocation counters cover the indicated loops only. The test rejects a full extra copy at admission or sustained allocation during lookups. It also checks exact and one-below budgets, mutable input and stream aliases, altered metadata and payloads, extreme offsets, empty tails, invalid strides, cancellation and retry.

## Integration boundary

The language owner's separate byte-literal candidate on b03096b has a 1 MiB combined text and byte budget per body, 8 MiB per package, and a 16 MiB encoded package limit. Its canonical Base64 JSON, text and compact paths remain independent. A 16 MiB raw payload cannot fit within the package limit even before framing. Its approximate Base64 size is 21.33 MiB. Inline constants already cache runtime bytes by literal identity and copy mutable public outputs.

For large values, a future explicitly versioned reader could validate bounded resource metadata alongside the plan, bind it to an approved payload set and resolve fixed occurrence IDs in both checked and guided execution. Unrecognized or missing resource support should fail before execution. Keep references inside the runtime for indexed reads. Passing the entire array through a mutable host boundary still requires a snapshot. The standalone experiment leaves production readers, generic collection semantics, file resolution, deferred paging and public byte types unchanged.
