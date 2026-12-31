# Frozen byte reference table

This additive component stores immutable bytes. It has no compiler or runtime dependency. It does not register a Give model profile or grant authority to a reader.

## Minimal reader

The trusted deployment binds the checked plan, table pin and expected references for every slot together. For a single raw byte input the use site can look like this.

```csharp
using Monad.Computation.Frozen;

static int Lookup(Stream frame, string approvedPin, string approvedId, int index)
{
    var expected = new FrozenReference(approvedId, FrozenReference.RawBytesTypeId);
    var table = FrozenTable.Load(frame, approvedPin, new FrozenTableLimits());
    table.Index.ValidateBindings([expected]);
    return table.Resolve(0, expected).ByteAt(index);
}
```

Load once per deployment and reuse the resolved immutable view across requests. Check the full expected vector, including dormant uses, before starting execution. Do not take the expected identities or approval pin from untrusted input. A hash commits to bytes. The enclosing application authenticates that commitment and checks type semantics, ownership, validators and authorized use. This layer treats the type ID as opaque.

## Building and consuming

1. The producer validates its output, counts bytes and incrementally hashes checked chunks. It supplies a FrozenBlob with the complete length and lowercase SHA-256, then a FrozenBinding per ordered occurrence with its type ID, byte offset and length.
2. Call FrozenTable.Create on a fresh private destination. Its opener returns a new readable stream at the exact start of each distinct payload. The table disposes each opened stream. Sources can replay chunks or read a bounded spool. The core verifies length, digest and EOF. Record the returned Pin and ReferenceAt values with the plan. Publish only after successful completion and closing the destination. Discard partial output on any failure.
3. Verify streams an entire frame with structural checks and no resident payload. Load independently checks the same frame and enforces local policy before reading payloads. Both leave the caller's stream open and expect EOF immediately after one frame. A multiplexed transport must expose a bounded substream. Cancellation is cooperative between records and chunks and cannot interrupt blocking provider code.
4. Resolve checks the expected ID and type at the requested slot. FrozenBytes exposes Count, checked index and Slice, plus ByteAt with the historical invalid-value failure. Views retain the entire backing. CopyTo writes into caller storage. ToArray returns a detached owned copy up to 1 MiB. No backing buffer or memory wrapper escapes.

## Version 1 frame

All integers are signed little-endian and nonnegative. Digests are 32 raw bytes on wire, 64 lowercase hex digits at the API.

| Section | Width | Fields |
| --- | ---: | --- |
| Header | 16 | ASCII GIVETB01, int32 blob count, int32 slot count |
| Each unique blob | 40 | Whole payload SHA-256, int64 length |
| Each occurrence | 112 | Reference ID, type ID, blob SHA-256, int64 offset, int64 length |
| Payload | variable | Complete unique blobs concatenated in descriptor order |

Blob rows strictly ascend by raw digest. Every blob is referenced. Slot order and multiplicity are significant. Identical slots share backing. A zero-length window may start at the end. The pin is SHA-256 of the header and all rows, through the last occurrence. It commits to payloads via their hashes. A separately recomputed reference ID covers ASCII `FrozenResources/reference/1`, one NUL and the final 80 bytes of the occurrence. The raw bytes type ID hashes UTF-8 `give.frozen.type.v1\0raw-bytes.v1\0bytes` with actual NUL separators. These two identities match the earlier studies.

Structural ceilings are 4,096 blobs, 65,536 slots, 256 MiB per blob, 1 GiB unique payload and 256 GiB total window lengths counting every occurrence. The maximum encoded directory is 7,503,888 bytes. Local defaults allow 1,024 blobs, 65,536 slots, 16 MiB per blob, 32 MiB stored, 256 MiB referenced and 64 MiB of unique builder input. Create applies all six limits. Load ignores the build-only allowance. A policy refusal raises FrozenTableLimitException independently of structural InvalidDataException. Neither policy nor structural ceilings measure process memory. Allow for metadata, transfer buffers, producer work, old generations and simultaneous loads separately.

## Bind a scalar reader

[Lookup](../../../examples/tables/README.md) is a complete source example.
`FrozenReader.Create(plan, index)` checks all computed uses of every
frozen input. The input record binds each bytes leaf in declaration order.
Its remaining numeric, bit, character and Boolean fields become dynamic
arguments. Use `reader.Inputs` to decode them. A plan that exports a raw
reference or performs an unsupported operation is refused even for an
unselected branch.

`reader.Pin` is SHA-256 of the following sequence. A length-prefixed field
begins with an unsigned 32-bit little-endian byte length.

1. Length-prefixed UTF-8 `give.frozen.reader.v1`.
2. Length-prefixed UTF-8 of the canonical `ScalarPlan.Write()`.
3. Length-prefixed 32 raw bytes of `index.Pin`.
4. The binding count as an unsigned 32-bit little-endian integer.
5. Each ordered reference ID and type ID, both length-prefixed raw digests.

The execution layer constructs `new FrozenRunner(reader, table, approvedPin)`.
The caller supplies the trusted approval. Each invocation receives an
array of dynamic arguments in the verified order. `RunChecked` retains
the reference semantics and `Run` uses scalar proofs. Both validate every
argument and account for actual byte visits. Neither authorizes a provider.
The [JavaScript binding](../../PipelineJS/Frozen.md) verifies the same input.

## Checks

Run from the source root with .NET 10 and Python 3. The separate checks project uses the compiler solely to produce a checked 64 KiB fixture.

```sh
export DOTNET_GCHeapHardLimit=20000000
dotnet build Experiments/FrozenTableChecks -c Release -p:NuGetAudit=false
dotnet Experiments/FrozenTableChecks/bin/Release/net10.0/FrozenTableChecks.dll > checks.log
python3 -B Experiments/FrozenTableChecks/check.py checks.log
```
