# Checked reads from a large external byte table

See [SharedPool](SharedPool.md) for the optional streamed multi-plan deployment experiment.

This standalone candidate uses the compiler and scalar evaluator from the supplied base archive. No production model tag, reader, compiler option or runtime limit changes. The only edit outside this project is an internal borrow in the earlier FrozenStore prototype, enabled only when this candidate compiles its sources. This experiment links the scalar runner source into its own executable to reach the same private demand engine. Do not reference that executable alongside Monad.MapExecution in a production host.

## Where the 1 MiB limit applies

In [Library.cs](../Runtime/Library.cs), ByteCount checks MaxUnits (1,048,576) and Validate calls ByteCount before cloning a byte array. ConcatBytes charges the combined length. Owned arguments cross that boundary in [ScalarRunner.cs](../MapExecution/ScalarRunner.cs). The inline ByteConstant also has a 1 MiB ceiling. Plan construction charges bytes together with UTF-8 literals per body, and the combined package limit is 8 MiB. Enlarging one of these limits would leave the others in place and change existing behavior.

The candidate uses an independently admitted immutable table for reads. Its handle carries a bounded view of one verified buffer. The checked engine already handles ReadOnlyMemory for ByteAt, ByteCount and Slice. The candidate injects this representation only at verified argument positions. It rejects escaping arrays, unbounded materialization and unrecognized consumers, including dormant ones. The ordinary argument path, result publication and inline readers stay unchanged. The host handle offers explicit Retain on an already checked window, refusing a result above MaxUnits before allocation and copying only that window. It never returns a Memory, ref or writable alias. A small long-lived window may keep its whole original blob resident.

## Candidate compiler boundary

The producer should evaluate and validate constants completely, compute reachability and retain independent use sites. This project starts with a checked scalar consumer and the materialized bytes. For example, the Give compiler can analyze this ordinary consumer with a table parameter and two dynamic integer arguments.

```csharp
record Query { bytes data; int i; int j; }
int main(Query q) { return q.data[q.i..^q.j][^1]; }
```

1. Build a [FrozenStore](../FrozenResources/README.md) and [FrozenManifest](../FrozenResources/Manifest.md) with one window per byte parameter. Supply ExternalBytes.TypeId for raw octets. The protocol experiment hashes the UTF-8 string formed by joining `give.frozen.type.v1`, `raw-bytes.v1` and `bytes` with single NULs and no final delimiter. This is a candidate identity only. A record handle with identical bytes has a different type and cannot be substituted.
2. Call `ExternalBytes.Bind(reader, model, uses)`. The returned document fixes the canonical scalar reader, the entire ordered manifest and the expected handle at every byte input in declaration order. Multiple positions may use one handle. Every distinct reference in this dedicated external table must be bound. Store the exact payload separately. Only independently reviewed builds may supply the approved SHA-256 of the document.
3. `ExternalBytes.Read(document, approvedPin)` rechecks the pin, lengths, model, canonical scalar encoding, complete reader operation set, bindings and aggregate references. The outer pin covers the exact manifest bytes, so the manifest commitment is derived only after verifying the enclosing snapshot. A changed operation, order, offset, type or payload identity requires a new approved binding. A correctly re-pinned malformed document still fails structural validation.
4. `info.Verify(payload)` streams the payload for independent integrity checks. `info.Load(payload, budget)` checks caller policy before reading and validates the actual stream regardless of prior verification. Reopen or rewind a stream between operations. A failed load publishes no handle. The host owns the linked reader for its deployment lifetime.
5. `linked.RunChecked([i,j])` and `linked.Run([i,j])` use the same verified plan. The first retains every dynamic check. The second uses proof guidance. Only integer fields may be supplied by requests. `linked.Table(0).Bytes` offers Count, ByteAt, Index, Slice, Range and Retain for checked host reads. From-end endpoints use `new Endpoint(distance, true)`. The candidate shares one boxed read-only view and one handle per distinct reference. Per-invocation frames and dynamic argument vectors remain independent.

The consumer can take a single bytes parameter or a flat record of bytes and int leaves. It can return int, bool or IntResult. The verifier permits byte field projections, immutable Copy and Select forwarding, Slice, ByteCount and ByteAt. Other numeric and guard operations still require normal scalar validation. It excludes step functions, nested inputs, writing, arbitrary BCL consumers, byte publication and guest Retain. The link deliberately accepts no callback or caller-provided table memory. Cancellation is checked around the bounded scalar call and during streamed verification. New language support for arbitrary closed construction, collection access or other targets remains separate work.

## Error semantics

| Operation | Behavior on invalid input |
|---|---|
| Direct ByteAt | InvalidDataException with `Byte index out of range.`, classified InvalidValue, status 5 |
| Bracket element, range or Slice | ArgumentOutOfRangeException from the same checked memory slice, classified Bounds, status 3 |
| Endpoints | Values outside 0 through Count reduce to an invalid offset before subtraction. This preserves Bounds for extreme negative distances. The end is exclusive. An empty window at Count is valid and an element at Count is invalid. |
| Ordinary owned array or explicit retained result above MaxUnits | InvalidDataException with `Value exceeds 1048576 units.` |
| Bad model, digest, type or use | InvalidDataException during admission, with the binding or offending slot where applicable |
| Host capacity | ResidencyException reporting the requested sizes and limits before payload reads. Retry with an appropriate policy. |

[The compiler's index lowering](../../Compiler/DataCompiler.Index.cs) supplies the distinction between direct and bracket reads. Tests compare values, exact exception types and messages, classification, Attempt error codes, guards, from-end and omitted endpoints, nested ranges and fault ordering. New error messages for model admission stay outside recoverable guest errors.

## Structure and policy

The local experiment uses no model version reservation. The descriptor contains three nonnegative little-endian 32-bit numbers for binding count, scalar byte length and manifest byte length. Canonical scalar UTF-8, canonical manifest bytes and the ordered bindings follow. Each binding is a raw 32-byte reference ID followed by a raw 32-byte type ID. No trailing bytes are legal. A detached descriptor has no meaning to an existing reader. The embedded parameterized scalar alone has no table attached. Existing readers never automatically fall back to that parameterized plan.

| Measure | Structural maximum | Default load policy |
|---|---:|---:|
| Bindings | 256 | 256 |
| Logical bytes including every alias | 1 GiB | 256 MiB |
| Distinct payload bytes | 1 GiB | 32 MiB |
| Single blob | 256 MiB | 16 MiB |
| Blob count | 4,096 in the manifest, further constrained by bound inputs | 1,024 |
| Scalar reader bytes | 1 MiB | Fixed |
| Manifest bytes | 7,503,888 | Fixed |

The earlier store's build budgets are independent of admissible model structure. The caller may reduce or increase residency policy without changing accepted model bytes. Structural and per-store budgets are logical measures. Hosts must additionally budget live stores, active views, requests, frames, temporary buffers, retained results and runtime overhead.

## Reproduce

Extract the supplied base.tar with SHA-256 `3cf55584bd68584a916fc8b3c4922cee5a7c9805c993be0ddd233a76ff531308`. Apply FrozenResources.patch (`14c2d0dc3f4fa4b45d1a85eaf9e9da5731015bb52e5f1d787470cc7da10e4ec3`), then FrozenManifest.patch (`7f120e31882075fad2169ff2bed962c9a15b886d942f11a2af4ab06b22f4ee59`), then this separate delta. In the isolated root run the following commands with .NET 10 and Python 3.

```sh
export DOTNET_GCHeapHardLimit=20000000
dotnet build Experiments/FrozenReads -c Release -p:NuGetAudit=false
dotnet Experiments/FrozenReads/bin/Release/net10.0/FrozenReads.dll > reads.log
python3 -B Experiments/FrozenReads/check_reads.py reads.log
```

The probe reports 13,206 comparisons and 93 refusal checks. It includes authentic checked and guided Give plans, legacy and byte-profile reader refusal, malformed hand-assembled documents with fresh pins, payload replacement, two distinct windows of one blob, quota retry, cancellation and concurrent execution after truncating the source file. A 16 MiB table bound to 64 fields shares one handle at the 1 GiB logical ceiling. Binding the same handle to 65 fields fails before output.

| Raw bytes | Descriptor bytes | Allocation during Load | Allocation during 1,048,576 direct reads | Allocation during 8,192 compiled calls |
|---:|---:|---:|---:|---:|
| 4,194,561 | 19,736 | 4,262,384 | 0 | 12,845,056 |
| 16,777,216 | 19,736 | 16,845,032 | 0 | 12,845,056 |

The figures are current-thread managed allocations on one Release run with a 512 MiB managed heap ceiling. Direct and compiled loops are warmed separately. The compiled path includes small frames, boxed scalars and argument vectors. Each size also runs 8,192 parallel calls with independent arguments. The Python control derives both content identities, type-bound handles, canonical manifest commitments and the two lookup checksums independently. No timing or speed claim is involved.
