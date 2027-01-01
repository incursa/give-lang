# Canonical frozen resource manifest

This advisory codec sits above the [isolated byte store](README.md). Its tag identifies only this experiment. No Give package, plan, module, bundle or model reader accepts it. The implementation has no dependencies on the evaluator, filesystem paths, schema registry, JSON or a particular collection.

## How a caller uses it

1. A producer fully evaluates, validates and serializes owned values. It calls `FrozenStore.Freeze` and supplies one verified type ID per source occurrence to `FrozenManifest.Build(store, types, payload)`. Build writes the canonical payload sequence and returns the model and a detached array of typed handles in occurrence order. Stage the output privately and publish only on success. Store each handle with its original plan occurrence, guards and source information.
2. `model.Encode()` returns a fresh manifest byte array. `model.Pin` is the lowercase SHA-256 of exactly those bytes. The enclosing trusted build must bind this pin **and each use's expected handle and type** to the program. Authenticating the manifest alone cannot prevent a caller replacing an entire use with another valid use from the same table. The lower-level store's occurrence-order pin serves a different purpose and cannot substitute for this pin.
3. `FrozenManifest.Read(input, trustedPin)` requires a bounded stream containing exactly one manifest. It validates metadata and the independently supplied pin. `model.ExportReferences()` returns a detached list in canonical order. `model.Length(handle)` validates the ID and expected type against this model. Verify every source use, including dormant branches. Unknown and mistyped references fail.
4. `model.Verify(payload)` streams every blob through SHA-256 with a 64 KiB scratch buffer, checking exact lengths and EOF. This is the integrity check for model admission without residency. Semantic checks of actual values, schema identities, lifetimes, validators, comparers and field order belong to the caller. The codec has no schema authority.
5. `model.Load(payload, new Residency(...))` enforces host capacity before reading any payload bytes and verifies the entire stream independently. A prior verification of another stream grants no right to skip checks. On success `resident.Resolve(handle)` returns a checked immutable view. Concurrent readers share backing storage. A retained view keeps its whole blob alive. Mutable host outputs still require a copy.

Read and Verify each consume a single frame ending at EOF. A transport with additional frames must bound the supplied streams. For separate verification and loading, reopen or rewind the payload. If a host needs immediate residency, Load also performs the byte checks. No partial store escapes on failure. Cancellation is cooperative between records and chunks. It cannot interrupt a blocked synchronous stream read.

## Bytes and identity

All numeric fields are fixed-width, nonnegative **little-endian** values. Set sign bits are rejected. SHA-256 fields are 32 raw bytes, ordered lexicographically as unsigned bytes. API strings are 64 lowercase hexadecimal digits. No padding, variable integers, string encodings for hashes or implicit endianness are permitted.

| Section | Bytes | Contents in order |
|---|---:|---|
| Header | 16 | Eight ASCII bytes `FRZMAN01`, 32-bit blob count, 32-bit reference count |
| Blob descriptor | 40 | SHA-256 of the complete blob, 64-bit byte length |
| Reference descriptor | 112 | Reference ID, type ID, blob SHA-256, 64-bit byte offset, 64-bit byte extent |

All blob descriptors precede all references. Each group is strictly increasing by its first field. Duplicate or unsorted entries fail even if the outer pin is recomputed. The separate payload stream is the exact concatenation of whole blobs in descriptor order. Every blob must be referenced. All-zero counts represent the empty table. A zero-length blob requires the SHA-256 of empty input at payload verification. Empty windows are legal at any in-range offset including the end.

Reference ID is SHA-256 over the ASCII bytes of `FrozenResources/reference/1`, one NUL byte and the final 80 bytes of the reference descriptor. An offset is checked against the blob length before comparing the extent with the remaining length. A change to type, target, offset or extent changes identity. An unrelated insertion or permutation of inputs leaves existing IDs stable. Equal ranges under distinct types get distinct handles sharing one payload. Equal handles are stored once. The enclosing program retains occurrence order and multiplicity. Reordering record fields changes the supplied bytes, and the codec never reorders fields inside a payload.

The conformance fixture uses the agreed record type derivation in test code only. Hash the UTF-8 bytes of these four components joined by single NUL bytes with no trailing delimiter. Components may not contain a NUL.

1. `give.frozen.type.v1`
2. `owned-record-json.v1`
3. `module` for a pinned module, or `package.` followed by the uppercase SHA-256 of EntryPackage.Write() for package-local types
4. The qualified port with its `@<lowercase module SHA-256>` or `@unit.Name` suffix

The test uses synthetic package and module digests and the same canonical ScalarJson bytes for both scopes. The record declares fields z then a. Their order is preserved. A future embedding must avoid a cycle between package hashing and manifest generation by specifying the exact pre-embedding package bytes to hash. The fixture does not authorize synthetic type IDs in production.

## Bounds and policy

The experimental model allows at most 4,096 blobs, 65,536 reference records, 256 MiB per blob, 1 GiB of distinct stored bytes and 256 GiB summed over unique typed window lengths. Header counts bound the manifest to 7,503,888 bytes before allocation. Metadata and decoded dictionaries consume additional managed memory. The builder accepts at most 65,536 input uses. Its prerequisite store separately charges every occurrence before deduplication. A future enclosing program must retain its own occurrence and work budgets.

The host defaults to 32 MiB total, 1,024 blobs and 16 MiB per blob. A smaller host gets a distinct `ResidencyException` before reading payload bytes. It does not redefine model validity. Malformed metadata or inconsistent bytes produce `InvalidDataException`. Neither model nor host payload budgets cap process RSS, operator allocations, concurrent deployments or retained old views.

## Reproduction

Apply FrozenResources.patch with SHA-256 `14c2d0dc3f4fa4b45d1a85eaf9e9da5731015bb52e5f1d787470cc7da10e4ec3` to b03096bcb567d76b435ab605c5db2fe37aa178aa, then the manifest delta. From that archive root run the following with .NET 10 and Python 3.

```sh
export DOTNET_GCHeapHardLimit=20000000
dotnet build Experiments/FrozenResources -c Release -p:NuGetAudit=false
dotnet Experiments/FrozenResources/bin/Release/net10.0/FrozenResources.dll
dotnet Experiments/FrozenResources/bin/Release/net10.0/FrozenResources.dll --manifest > manifest-result.json
python3 -B Experiments/FrozenResources/check_manifest.py manifest-result.json
```

The independent encoder checks all 696 manifest bytes, all 47 payload bytes, six use handles and pin `16f46d597f92398a4adb9829db9a6e33807327430201a0005ee9ceadd049dd2c`. Additional controls cover reversed input order, duplicate metadata, altered and recomputed hashes, typed redirection, stale handles after replacement, stable IDs after unrelated additions, empty windows and streams, offsets near integer extremes, cancellation, retries and changed payloads. Synthetic descriptors exercise large model limits without allocating their declared payloads.

The 4 MiB table and 16 MiB record fixture occupies 20,971,520 resident payload bytes. Its 13 plan uses reduce to five unique typed references totaling 37,748,752 logical bytes. The Release verification run allocated 131,664 bytes on the current thread for the 20 MiB streaming check. A host set one byte below the payload size refused admission without consuming the stream. A retry at the exact limit succeeded. The warmed scan of 1,048,576 rows used zero additional managed bytes on that thread. These are allocation observations for simulated lookups, independent of the production evaluators.
