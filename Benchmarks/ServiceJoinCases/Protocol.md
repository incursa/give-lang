# Slot 25 proposal · Balance on the CLR

This directory admits cold JIT inputs only. It has no timer, collector, lock acquisition or Native AOT build. The schedule is a proposal pending a second gate.

## Question and controls

Does awaiting one pending operand directly inside the existing Join boundary change elapsed time or managed bytes per request when Asset suspends and Offset is already successful? Use stage27 as the control and stage27 plus the isolated join03 runtime edit as the candidate. Keep Claim, Capture, both provider calls, exception handling, and the emitted Balance method unchanged. This experiment concerns CLR task handling. It cannot establish a language-wide change.

| Case | Asset | Offset | Expected candidate path |
| --- | --- | --- | --- |
| asset-held (primary) | held | cached | await left |
| asset-held-fresh | held | fresh | await left |
| offset-held | cached | held | await right |
| both-held | held | held | WhenAll fallback |
| cached | cached | cached | skip Join |
| fresh | fresh | fresh | skip Join |

Use the Slot 23 little-endian identifiers 1 through 2,048. Asset returns id + 17 and Offset returns 3 × id + 11. The oracle checks every reply against 4 × id + 28 and compares exact start, release, settlement and reply order. All answers exceed the small integer task cache. Cached means a task from a pre-created table. Fresh means Task.FromResult called per provider invocation. Cold checks test reference identity, including a second fresh construction. The result trace alone cannot distinguish these cases.

Held means a distinct incomplete TaskCompletionSource per held call, settled inline only after both starts and an incomplete outer result. In both-held, settle Asset first and require the outer result to remain pending through the second release. Reverse settlement, faults, cancellation, null tasks, tracing and CLR ambient context use the original 120 controls per build from ServiceBalance. Those controls preserve the direct C# differences on exceptional paths. Direct C# invokes the providers directly. Matched C# retains five async scopes and WhenAll. Both use the previously checked source bytes. These are deterministic suspensions under serial caller control with no network, queue, caller overlap or injected delay. Branch attribution is inferred from source and forced task states.

## Exact inputs and cold replay

Use private copies, a separate output directory per run, the approved external GIVE_LAB_HOLD path and the offline feed in Benchmarks/ScoreCapture/packages.json. The ordinary Slot 23 evidence archive is read-only. Its manifest supplies the reference hashes, deployment dependencies, environment controls, old fault outcomes and two shared traces. Use Python 3.14.2, SDK 10.0.302, macOS arm64 and self-contained .NET 10.0.16. The patch and stage paths below are private reproduction inputs.

| Input | Pin |
| --- | --- |
| git archive b100aebbecf4087dd3efb3c330590678d808e6d5 | 7edd032714bb9f9abe679a62798c1afc8f19b88dc65879503288f7a0c07b233c |
| stage27.patch | 3787b7274c7ee8a4654014379bd312134cde1cb1fd20b3ba9f82e531386ee9ba |
| stage27 tree before the test patch | efd2d4c7bc074b4700d2cf93c9f60330e0572745 |
| join03-production.patch | e038970f0adca7fdafcbe0d7562c85427b2f07a625ebba5c60b788cf7ced62b3 |
| Slot 23 ordinary archive | c140cac6be89371280186f0cd851206046df67a268e42d7e9559bf002a99b712 |
| MatchedFlows.dll in both deployments | 490c5db90f7336b64558e80e1ae29dfb1a0263d2dfb5708a648856c9051605a8 |
| stage27 Monad.Runtime.dll | 7677e31f2b6b37cd587aae32662f6036e223e2ae1b7c5796b0abc8e09f462f61 |
| join03 Monad.Runtime.dll | c935db77185d7ef15a3594dff70bd9243627f47b45e6b2db8f915555fb0134d8 |
| schedule.json | e6c6578c107696d4b0369d4b09182168804da96069710156c0122929a41d03f0 |

Verify the input digests above. Extract two copies of base.tar into fresh src and trial under W and apply stage27.patch via git apply --binary in each. Apply join03-production.patch via patch -F 0 -p1 only in trial. Apply the test patch in src. Set W, ARCHIVE and GIVE_LAB_HOLD to absolute paths and put the seven pinned packages under W/feed. Use a fresh W/home, W/temp and W/packages. Reproduce the same production command in each tree, or point the preflight directly to prior verified prod27 outputs.

```sh
set -eu
guard() { test -d "$(dirname "${GIVE_LAB_HOLD:?}")" && test ! -e "$GIVE_LAB_HOLD" || exit 77; }
gate() { guard; "$@"; }
export DOTNET_PROCESSOR_COUNT=2 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=true
export DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true MSBUILDDISABLENODEREUSE=1
export DOTNET_CLI_HOME="$W/home" TMPDIR="$W/temp/" NUGET_PACKAGES="$W/packages"
export RestoreSources="$W/feed" NuGetAudit=false UseSharedCompilation=false EnableSourceControlManagerQueries=false
for side in src trial; do
    cd "$W/$side"
    out="$PWD/tmp/prod27"
    gate mkdir -p "$out"
    gate dotnet build Experiments/Library -m:2 -nr:false -c Release -v:q \
      -p:UseSharedCompilation=false -p:EnableSourceControlManagerQueries=false \
      --source "$W/feed" -p:NuGetAudit=false --artifacts-path "$out/build"
    tool="$out/build/bin/Library/release/Monad.Library.dll"
    gate dotnet "$tool" build Benchmarks/MatchedMore/Flows.msproj.json "$out/flows"
    guard
    dotnet "$tool" inspect Benchmarks/MatchedMore/Flows.msproj.json > "$out/flows.json"
done
cd "$W/src"
gate python3 -B Benchmarks/ServiceJoinCases/test_preflight.py
gate python3 -B Benchmarks/ServiceJoinCases/preflight.py --archive "$ARCHIVE" --feed "$W/feed" \
    --stage "$W/src/tmp/prod27" --trial "$W/trial/tmp/prod27" --out "$W/jit"
```

One managed caller is published against the control, cloned privately, and only Monad.Runtime.dll replaced. Check 188 shared files against the earlier JIT deployment and the entire deployment against the other build except for that runtime. The report records hashes, all 120 diagnostic answers per build, independent trace digests and provider counts in cached, fresh, held order for all 36 cold launches. Compare the resulting preflight.json files on reapplication. No cold check contributes to a performance statistic.

## Proposed measurement gate

Before any measurement, separately authorize the native builds, verify the production and candidate proof logs for these exact runtime sources, and refreeze the eventual measurement driver and all of its JIT and AOT deployments. Require target-specific parity including all six oracle traces per arm, control checks with tracing off and on, the route and graph pins, all 864 schedule keys, the runtime and all installed dependencies. Keep instrumented task-identity checks outside measured paths. Require identical work digests in first pass, warm-up and every batch. Reject any pin or trace drift. Collection requires a fresh explicit exclusive grant, shared external HOLD and lock verified for the entire run, and one fresh destination. Preserve all stdout, stderr, exit codes, block load snapshots and failed attempts. Stop on an admission or launch failure and release promptly. No retry or adaptive truncation.

Use schedule.json exactly. Twelve blocks each contain all six cases, JIT and Native AOT, each build and three arms. Shuffle cells in each odd block using Python Random(3125). Use control then candidate with the same arm permutation in each cell, cycling all six permutations. Reverse each odd block exactly in the following block. Run serially with one advertised processor and JIT tiering disabled. Budget roughly 4–7 reserved minutes, subject to host load.

Reuse ServiceLatency batching. Keep the first 2,048 requests separate, four warm passes, 16 batches of four passes each and a separate individual timestamp diagnostic with empty-clock samples. Exclude process startup. Record per-launch median batch mean ns/request, aggregate throughput, process user plus system CPU/request and managed bytes/request separately. Suppress CPU ratios below 100 total CPU microseconds in either arm. Treat individual latencies as diagnostic only, including empty medians of zero or quantized readings. No offered-load or tail claim.

For each case and runtime publish all 12 within-block candidate/control time ratios and byte differences for each arm plus Give/direct and Give/matched on each build. Include absolute times and bytes, median, range, sorted positions 3 and 10, odd/even medians, sign splits and possible slowdowns. Use the ServiceVariants screen of a median ratio at least 1.05 or at most 0.95 with positions 3–10 excluding one. Flag a possible slowdown when position 10 reaches 1.05. Flag concurrent C# drift and order disagreement, keep adverse cases and treat secondary comparisons as exploratory. Neither a detected gap nor a change in managed bytes identifies the allocating type. Do not combine this schedule with prior slots.
