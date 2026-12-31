# Sharing checked byte tables across plans

This opt-in extension uses the existing FrozenManifest and ExternalBytes experiment formats. It changes no Give source, model tags, installed reader or owned byte limits.

## Trust and use

1. Finish checking and validating each required producer, including its dependencies. A trusted producer can incrementally hash bounded owned chunks and store an immutable stream with its length and digest. `FrozenManifest.DescribeBlob(blob, ExternalBytes.TypeId, offset, length)` builds one typed reference from that commitment without needing the entire value in a caller array. Existing multi-reference manifests also work.
2. Bind each scalar reader with `ExternalBytes.Bind`. At deployment use `ExternalBytes.Read` with approved document digests. The independent deployment approval is `SharedPool.Commitment(readers)`, SHA-256 over ASCII `FrozenReads/shared-pool/1`, one zero byte and each raw 32-byte document digest in slot order. It commits transitively to code, ordered typed windows, lengths and payload hashes. Treat the slot order as part of the trusted dispatch contract. Approval must come from outside the data provider. Digest matching cannot validate a producer's permissions or rebuild dependencies.
3. Call `SharedPool.Build(readers, approvedPin, open, budget, previous, token)`. For each missing distinct blob, open must return a fresh readable stream ending exactly at that blob's end. Build disposes the stream. It reads in at most 64 KiB chunks through a private transfer buffer per opened source, checks EOF and verifies the digest of the final owned bytes. Cancellation is cooperative between chunks and cannot interrupt a blocked provider. A failed generation is never returned. Retry with fresh streams.
4. Publish the completed immutable generation as a unit. Resolve a slot, then use `pool[slot].RunChecked(inputs)` or `Run(inputs)`. A call uses its own arguments. Each typed reference shares a handle across plans. A different window shares only the backing. Read-only access stays within the approved window. Explicit Retain copies at most 1 MiB. The pool does not bypass the ordinary 1 MiB owned or inline byte limits or 8 MiB package literal limit.

## Accounting and invalidation

All admission checks precede opening any payload. The experiment admits up to 4,096 plan slots, 65,536 bindings, 4,096 distinct blobs, 1 GiB stored and 256 GiB logically referenced. Existing manifest, scalar and binding limits apply independently. Hosts supply lower PoolBudget ceilings. References charge every occurrence. Stored bytes include the entire backing, even for a zero-length view. BuildBytes counts new unique payload bytes per attempt. Overlap counts the previous generation plus new payloads. RetiredBytes measures the size of old backings absent from the replacement. Invalidations counts changed and removed old slots. New slots count toward plan and binding limits.

An unchanged document at the same slot reuses the linked reader. Code-only edits can reuse all verified storage. A changed digest requires approval of the affected readers and deployment, and loads only missing blobs. Unchanged bytes can be shared after the compiler has independently rechecked a changed producer. A changed input stream is never consulted when the approved identity is already resident. There is no mutable global cache, revocation of old handles, or chain of previous pools. A live reader can keep old bytes alive. The overlap policy covers a single transition. The host must separately bound older generations, parallel builds, retries, stream providers, compiler preparation, metadata, scratch and invocation frames. This is eager, contiguous residency per unique blob.

## Replay

From the repository root, run with .NET 10 and Python 3.10 or newer.

```sh
export DOTNET_GCHeapHardLimit=20000000
dotnet build Experiments/FrozenReads -c Release -p:NuGetAudit=false
dotnet Experiments/FrozenReads/bin/Release/net10.0/FrozenReads.dll --pool > pool.log
python3 -B Experiments/FrozenReads/check_pool.py pool.log
```

The fixture repeats actual 64 KiB checked Give outputs through short, nonseekable reads. Neither the compiler nor the stream provider creates a 4 or 16 MiB input array. Five readers with 40 MiB plus one byte of logical use load 20 MiB in two opens. Replacing the 4 MiB table invalidates two slots, requires one new stream and admits exactly 24 MiB overlap. Tests cover old and new active generations, cancellation, service retry, reordered and stale pins, corrupt and trailing data, one-less quotas, empty windows, removed slots, code-only changes, scratch mutation, 8,192 parallel reads and detached copies. The allocation check measures synchronous managed bytes during initial Build only. The companion script independently derives the three payload digests and both deployment commitments from the reported reader pins.
