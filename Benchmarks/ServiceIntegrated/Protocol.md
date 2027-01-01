# Integrated service comparison

This harness compares the signed b100aeb archive, that archive with seq.patch, and a separately pinned final input. The integrated arm may be a verification patch. Use its actual hash and label and reserve release claims for verified release bytes. Keep the [closed provider experiment](../ServiceClosed/Protocol.md) separate. The two studies share a reservation and a manifest, with different cases, schedules and archives. Earlier captures provide expected outputs and artifact identities only.

## Admission

Use the existing [Quote](../ServiceVariants/README.md), [Directory](../ServiceDirectory/README.md) and [Balance](../ServiceBalance/README.md) hosts unmodified. The reference driver omits isolation and some failure semantics. Matched C# is the primary host comparator. Its boundary preserves independent CLR provider scopes, cancellation and error behavior on the tested cases. Never infer language requirements from AsyncLocal or synchronization context costs. Each arm runs in its own fresh process with only its selected revision loaded.

| Export | Completed requests | Pending request before explicit release |
| --- | --- | --- |
| Quote | One denied authorization or three successful callbacks | Gate and lookup attempted, service and lookup pending, publication absent |
| Directory | Three cached dependent reads | Resolve and service pending, no Fetch or Badge |
| Balance | Both independent reads cached | Both admitted, Offset settled, Asset and service pending |
| Closed Quote | Denial or authorization, pure Rate and publication | Authorization and service pending, arithmetic and publication deferred |

Each traversal consumes the same 2,048 ascending signed integers. Reuse independent callback and result oracles. Verify immediate completion or pending frontiers and drain each request before issuing the next. The controls exercise traced and untraced calls, wrong and null tasks, two pending providers, reversed settlement, fault ordering, cancellation, duplicate delegates and rebind where supported. Every arm must match its own recorded answers. Require 2,250 ordinary controls plus 126 exact traversals, then 486 closed controls and 36 exact traversals. A failed gate stops admission. No hostile callback enters timing. Preserve prior failure and reentry evidence as historical, and supply the corresponding exact release evidence for parity, dual admission, context transfer, lifetime, trace selection, reentry and provider fallback independently. The manifest hashes those external reports. Inspect the reports before authorizing measurement. The validator cannot infer test semantics from a digest.

Require all projects to share the runtime for each build. Directory and Balance must consume the same MatchedFlows.dll. Check plan and source identity, export signatures, ordered vs independent lowering, original .NET images and generated C# hashes. Require the signed and seq compiler closures and emitted images from Slot 04. Also preserve the seq caller deployments from Slots 18, 20 and 22. Pin compiler and published files, both linked Native AOT executables and JIT inputs. Reusing a DLL hash does not establish identical Native AOT instructions. The closed companion adds a separate Quoting.dll from the final compiler with the same runtime. Retain seq, same-DLL open and bound, direct, isolated closed and isolated dynamic C#. Only this experiment uses the pure unchecked Rate(x) = x * 3 + 1. It holds authorization instead of the dynamic lookup. Verify the two dynamic callbacks, private untraced core and trace/cancellation fallback in the release evidence.

## Schedule and interpretation

Project the [seeded seven-case order](../ServiceLatency/README.md) onto 12 blocks. In each odd block take the next permutation of direct, matched and Give for all three builds. Insert seq at index 0, 1, 2, 0, 1, 2 respectively in the signed/final pair. Reverse each even block in full. Thus each build order and each arm order occurs twice per cell, and each rival leads six times. Run 12 × 7 cases × 2 deployments × 3 builds × 3 arms = 1,512 processes. Next run the unchanged 432-process [closed schedule](../ServiceCore/Protocol.md) in the same reservation. Stop on any failure and keep each written row. Dates in raw rows are UTC wall clock at launch for audit. Preserve the ordered keys, reject duplicate or decreasing UTC stamps and investigate clock adjustments separately. UTC deltas include host activity and process startup. All service metrics come from the in-process clocks.

Keep the first traversal, four work-checked warmups, 16 batches of 8,192 requests per process and 2,048 individual and empty clock diagnostics. Work and reply digest cover each traversal. Primary ordinary contrast is final / signed, with final / seq and seq / signed separately for each arm. Primary closed contrast is bound / open. Include matched and direct comparisons, intervals and slowdowns. Keep process CPU, batch elapsed time, managed allocation and first traversal separate. Allocation is process-wide managed bytes per request. It measures neither retained bytes nor peak process memory. No CPU ratio when any process reports under 100 CPU microseconds in measured batches.

Pair process medians of batch means within blocks. Retain every pair, median, min/max, sorted positions 3 and 10, odd/even and numerator-first vs denominator-first medians in that order. Flag magnitude at least 5% if the exploratory interval excludes parity. Inspect control drift and report all adverse directions. Repeatable revision changes above 10% merit investigation. No adaptive reruns, exclusions, pooling or claims of independent blocks. No portfolio or service-tail claims. Individual readings are quantized even when median empty cost is zero.

## Reproduction

Offline review starts with the pinned harness tree, previous anchor bundles, this directory, Python 3.10+ and the two archives. No installed SDK is required for offline replay. Run the script by path to preserve its imports. Source and order hashes must match. On the build machine the reference host is Apple M4 Pro arm64 with SDK 10.0.302, macOS 27.2.1 build 26B131 and self-contained .NET 10.0.16. The SDK compiles and links. Each driver reports its runtime version, dynamic-code flag and processor count. They serve different purposes. Do not relabel another SDK as this campaign. Environment or SDK drift requires its own anchor and series. Store actual input hashes even if release packaging uses another SDK or an embedded PDB path changes.

~~~sh
dir=Benchmarks/ServiceIntegrated
python3 -B "$dir/test_integrated.py"
python3 -B "$dir/integrate.py" --replay "$DEST/ordinary/evidence.json.gz" --group ordinary \
    --manifest-sha256 "$PIN" --sha256 "$ORDINARY_SHA" > ordinary-summary.json
python3 -B "$dir/integrate.py" --replay "$DEST/closed/evidence.json.gz" --group closed \
    --manifest-sha256 "$PIN" --sha256 "$CLOSED_SHA" > closed-summary.json
~~~

### Build and preflight outside the reservation

Set `SHARED_LOCK` and `HOLD` to the absolute paths agreed with the host owner. Use that one lock across all workspaces. Both files must live outside the private experiment tree. The reservation file exists only during an assigned slot. The experiment checks both settings against the paths passed to the collection command. Offline replay needs neither file.

~~~sh
export GIVE_LAB_LOCK="$SHARED_LOCK" GIVE_LAB_HOLD="$HOLD"
~~~

Several historical build helpers include the original host's temporary hold path. Their exact file digests are part of the archived captures. Keep those files unchanged when verifying earlier evidence. Before launching a helper from a different workspace, check the shared reservation above.

Use separate private extractions. Supply the original signed archive SHA-256 7edd032714bb9f9abe679a62798c1afc8f19b88dc65879503288f7a0c07b233c and seq.patch 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3. Verify the final archive or overlay SHA before using it. Require Release, two build processors, -m:2 -nr:false, offline pinned packs and historical --artifacts-path convention. Use absolute directories, the original service projects and existing work roots. Follow the [offline procedure](../ServiceLatency/README.md) through the ordinary Quote and Flows build and inputs. Keep the already staged seq callers unchanged. Build missing signed and final callers only in fresh private workspaces. For the closed arm follow the [companion procedure](../ServiceCore/Protocol.md) with the exact final source and preserved Slot 16 original drivers. There is no need to execute historical collectors. Use the linked scripts for builds only.

~~~sh
python3 -B Benchmarks/ServiceVariants/build.py "$SIGNED" "$FINAL"
for w in "$SIGNED" "$FINAL"; do
    sh Benchmarks/ServiceDirectory/build.sh "$w"
    sh Benchmarks/ServiceBalance/build.sh "$w"
done
# Bash or zsh. Supply additional --proof paths as needed. Use unique filenames.
inputs=(--signed "$SIGNED" --seq "$SEQ_OUT" --final "$FINAL" --closed "$CLOSED"
        --archive "$BASE_TAR" --seq-patch "$SEQ_PATCH" --release "$RELEASE"
        --release-sha256 "$RELEASE_SHA" --proof "$PARITY_REPORT" --proof "$PROVIDER_REPORT"
        --pins "$PINS")
python3 -B "$dir/integrate.py" "${inputs[@]}"
~~~

Review and externally pin the printed manifest digest before measurement. Supply a fresh destination. The approved command is available only under one exclusive grant on the original host. It uses the shared lock once, monitors the reservation, saves snapshots before and after each block, verifies all pins at both ends and unlocks before archiving. Preserve raw rows on any interruption. Both archives include the manifest, per-process UTC, keys, stdout, stderr, exit codes and host snapshots. Their independent hashes and replay summaries are written after release.

~~~sh
python3 -B "$dir/integrate.py" "${inputs[@]}" --manifest-sha256 "$PIN" \
    --approved-output "$DEST" --lock "$SHARED_LOCK" --hold "$HOLD"
~~~

## Offered load is a separate experiment

Reuse the service binaries, matched and direct algorithms, work fixtures and fault oracle. The current Job has one pending gate and mutable counters. Its loop waits for a response before sending another. It cannot represent a fixed offered load under queueing. A future driver would need independent scheduled arrivals, separate request state, the same bounded admission policy, a controlled provider-delay and error trace and a drain check. Measure scheduled-arrival-to-settlement including queue wait, actual achieved rate, misses, overload, errors, CPU and throughput. Require matched offered load and comparable error rates, independent repeats and at least 100 independent observations for p95 and 1,000 for p99. The batch series does not run this experiment.
