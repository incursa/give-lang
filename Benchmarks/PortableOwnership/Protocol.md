# Slot 27 proposal · Portable state ownership

## Question and fixed comparison

Do the CLR portable runners protect scalar values at the public API and preserve the same answers, budgets and recordings while changing private state storage? Compare stage35b to that tree plus runtime31A only. Base tree `b49a6ad152823b4652802b7e6793e5cfbe7b6395`, candidate `5f25027a8af28da97a7e023313307fa8097ff5ae`. This patch changes three mechanisms together. Attribute differences to a revision and workload, without subtracting control costs or inferring particular allocating objects.

Use the [published allocation method](../PortableTransfer/Protocol.md) on the same offline .NET 10.0.16 self-contained arm64 JIT host. Publish one caller against each private tree. Require identical caller bytes, managed dependencies except for the execution assembly, identical serialized entry packages and plan versions, and matching source digests. No generated target, elapsed, native, latency or cross-language claim.

## Workloads

- Marks.Latest builds the imported ordinary `Series<char>` via private Build and `Push<char>`. Even and odd positions alternate U+1F686 and U+10437. Read the last scalar or a BMP fallback. A separate Pick check reads interior, first, last and missing positions. Check both scalar values and lengths that cross growth boundaries. Only candidate Latest should admit private char state transfer. This route also publishes a char and therefore includes output ownership.
- Direct.Run carries a two-int record with a final unconditional Record. Copy the former second field into first and update second using the former first plus the one-based index. Consume both fields. Only the prepared candidate should mark the Fold instruction for carrier reuse. Check an independent recurrence and a late failure in a second leaf that the final reader does not select.
- Reuse.Run uses the previous Slot 26 conditional prior-record return. Require the exact original entry bytes. Neither revision should enable carrier reuse here. The checked Fold engine is a separate control.
- Boundary.EchoChar(U+1F686) and EchoBit(1) exercise both admission and publication of the same preboxed input. Check input and repeated result identities separately from value equality, including other valid scalars and bit zero. EchoInt(17) controls for an already detached type. Two identity crossings share one end-to-end counter. This cannot isolate admission from publication.

For each size-dependent route fix sizes 17 and 512. The three identity cases have one input each. Invoke each cell separately through prepared Run and unmetered RunChecked. Check zero, one, two, repeated and descending sizes, supplementary values, trace and cursor digests, first refused resources and direct Fold call limits outside sampling. An ordinary cursor observer disables column transfer. The application log caps at 4,096 events, so truncated logs check only a prefix. Reflection is a cold eligibility check only. Reject mismatched values, plans, eligibility, budgets, traces or unexpected host behavior before admission.

## Conditional allocation protocol

Require a separate approval against the frozen manifest before collecting. Two fresh pairs in AB then BA order, four serial processes. Each process uses the same archived package bytes and ordered eighteen cells. Prebox arguments outside counters. Separate package read, binding and runner creation, first invocation with any lazy preparation, then three warm-up and nine retained batches. At 17 visits and on identity use eight calls per batch. At 512 visits use one call per batch. Use GC.GetAllocatedBytesForCurrentThread on a single synchronous worker with tiering off. Verify typed results and observable identity without allocating assertion data in the sampling path. Keep compilation, verification traces, file IO, rendering and evidence checks outside counters.

Retain all counters including setup, first and warm-up. Report steady managed B/call using each process median and range, separately for each revision, input and engine. Show both paired deltas, reversals, adverse boundary costs, controls and sample variation. Mark sample CV above 10% or range above 25% of the median as noisy. There is no trimming or replacement. Treat initial and first-use costs as order-sensitive diagnostics. No timers or allocation observations are needed for the admission command.

## Offline commands

Use the existing external GIVE_LAB_HOLD path. Require its absence before any work. Set W to a fresh private workspace containing base.tar from b100aebbecf4087dd3efb3c330590678d808e6d5, stage27.patch, stage35b.patch, runtime31A.patch and the seven pinned packages in feed. Exact hashes are in audit.py. With git apply --check --whitespace=error then git apply --whitespace=error at each step, apply stage27 (tree efd2d4c7bc074b4700d2cf93c9f60330e0572745) and stage35b in W/base. Verify the base tree. Clone to W/candidate and apply only runtime31A. Verify the candidate tree before applying the new benchmark files there. Use SDK 10.0.302. Omit debug symbols in both private builds to avoid embedding the absolute path in the DLL metadata.

```sh
set -eu
guard() { test -d "$(dirname "${GIVE_LAB_HOLD:?}")" && test ! -e "$GIVE_LAB_HOLD" || exit 77; }
gate() { guard; "$@"; }
H="$W/candidate/Benchmarks/PortableOwnership"
LAB="$W/admission"
gate sh "$H/prepare.sh" "$W" admission
```

Review the printed manifest digest and set PIN to the approved value. Verify performs no deployment calls. The regular preflight checks both compilers, both schedulers, the plan gate and complete workloads with counter reads disabled. The initial six operations use identical entry bytes. Pick and Trap are correctness controls only.

```sh
gate python3 -B "$H/audit.py" verify "$LAB" "$PIN"
```

Only after separate allocation approval, set GIVE_OWNERSHIP_APPROVED to the exact reviewed PIN and run the allocation verb once. The driver writes all four arms in order to a new directory. Supply its reviewed raw digest to replay. No timing path exists.

```sh
gate python3 -B "$H/audit.py" allocation "$LAB" "$PIN"
guard
python3 -B "$H/audit.py" replay "$LAB/allocation/raw.json.gz" "$RAW_PIN" "$PIN" > "$W/replay.json"
gate cmp "$LAB/allocation/summary.json" "$W/replay.json"
```
