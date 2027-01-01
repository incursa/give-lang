# Private offline plan · Balance

[Protocol](Protocol.md) · [Static verifier](plan33.py) · [Original deployment procedure](../BalanceSuspension/Admission.md)

The plan reads source and prior evidence only. No build, launch, measurement or reservation is implied. From the integrated checkout with Python 3.10+ and an existing parent directory for the absent external GIVE_LAB_HOLD, run

```sh
set -eu
guard() { test -d "$(dirname "${GIVE_LAB_HOLD:?}")" && test ! -e "$GIVE_LAB_HOLD" || exit 96; }
gate() { guard; "$@"; }
H=Benchmarks/OperandSuspension
gate python3 -B "$H/test_plan33.py"
gate python3 -B "$H/plan33.py"
```

The canonical JSON, including its final newline, hashes to `6072c1be2cc3a9319c2095bc7848f6e07fe9f92415e9d5faef45255d933ef396`. The order alone hashes to `161487da593903a05003b73ada05d814bccf020e4b71f55fa0f8ebea0ac874fd`. The plan replays the Slot 30 cold archive and checks the schedule against the archived manifest. Supply `--sources "$W/source" "$W/candidate" "$PATCH"` to check both private trees and the exact delta. Static verification does not assign a runtime DLL digest to new code.

## Managed production stage, only after separate authorization

Use two clean private copies of stage38b.tar, SHA-256 `5b6eabfb8b872aa2c684468b9753ae080bf4c6059d88d9222fc5f070f7eff96c`, tree `bdc5238edbb04eccfed1a565cd9f98068842aa8f`. Add this harness to source. In candidate only, verify balance39c.patch SHA-256 `d5cd6f6ad3833b39367b4c9ef23df6230b518b2e2fd4e25d51e1c28e1e50e3e4` and use git apply --check --whitespace=error then git apply --whitespace=error. Only Experiments/Runtime/AsyncIndependent.cs changes. The .38b file matches Slot 30's async03 source. The new file hashes to `439f896f94c97eac7ea0a2c87fb21dd940c179ddb9c03d5cc6de2e6e3304b671`.

Use the pinned M4 Pro arm64 host, macOS 27.2.1 build 26B131 and SDK 10.0.302. Use absolute W and PATCH paths. Stage isolated copies of the seven local packages from the prior offline feed and cache. Require feed and extracted package hashes to match Benchmarks/ScoreCapture/packages.json. Keep fresh private home and temp directories. No fallback source. Follow the original production output suffix so the two builds have the same relative layout.

```sh
export DOTNET_PROCESSOR_COUNT=2 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=true
export DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true MSBUILDDISABLENODEREUSE=1
export DOTNET_CLI_HOME="$W/home" TMPDIR="$W/temp/" NUGET_PACKAGES="$W/packages"
export RestoreSources="$W/feed" NuGetAudit=false UseSharedCompilation=false EnableSourceControlManagerQueries=false
H="$W/source/Benchmarks/OperandSuspension"
gate python3 -B "$H/plan33.py" --sources "$W/source" "$W/candidate" "$PATCH"
for side in source candidate; do
    gate cd "$W/$side"
    out="$PWD/tmp/prod27"
    gate test ! -e "$out"
    gate mkdir -p "$out"
    gate dotnet build Experiments/Library -m:2 -nr:false -c Release -v:q \
      -p:UseSharedCompilation=false -p:EnableSourceControlManagerQueries=false \
      --source "$W/feed" -p:NuGetAudit=false --artifacts-path "$out/build"
    tool="$out/build/bin/Library/release/Monad.Library.dll"
    gate dotnet "$tool" build Benchmarks/MatchedMore/Flows.msproj.json "$out/flows"
    guard
    dotnet "$tool" inspect Benchmarks/MatchedMore/Flows.msproj.json > "$out/flows.json"
done
gate python3 -B "$H/plan33.py" --sources "$W/source" "$W/candidate" "$PATCH" \
  --outputs "$W/source/tmp/prod27" "$W/candidate/tmp/prod27"
```

The output check reads files without loading assemblies. Both flow DLLs must match the original `490c5db90f7336b64558e80e1ae29dfb1a0263d2dfb5708a648856c9051605a8`, inspection `5c514f028987861a238c6f52b06a614de2c61503dee044488438d91296091e8e` and API `5a491c6e32c970a8a358d60bf9ee275376e271003509cd24184f5ade24215e27` after checking and removing only runtimeSha256 and using the canonical encoding. Require the runtime beside the compiler to match its emitted copy on each side and the two runtime hashes to differ. Preserve both raw APIs, inspections, compiler and runtime pins. A change to a pin requires review before proceeding.

Asset and Offset are read-only int → int imports in slots 2 and 3. Both depend only on the account in slot 1. The unique root in slot 4 adds their results. Require async-independent, independent-int-pair, two callback sites, one join and one shared input. An equal operation count alone would miss exchanged providers.

## Future caller plan

Only after approval of the exact managed pair and a separate native slot, stage the same controls as BalanceSuspension/deploy.py from the pinned Slot 23 and 25 evidence. Use a new destination with Slot 33's order and revision names. The historical top-level deployment scripts have hardcoded old pins and are unsuitable as entry points. Reuse ServiceJoinRun/build.py's deploy helper once for Release self-contained JIT and once per side for AOT, serially. Use the original approved OpenSSL and Brotli linker paths. Set DebugType=none and DebugSymbols=false for caller publication only, target osx-arm64 and RuntimeFrameworkVersion=10.0.16 and retain single-threaded ILC.

Copy the JIT deployment privately and replace only Monad.Runtime.dll on the candidate side. Require identical JoinRun.dll across JIT and both ILC inputs with SHA-256 `ce2f47ae0233e5a70779a7d10205f1f798c6de81b1116beac655d5431cd04a9f`. Check the exact response-file references to each side's runtime and flow, compare normalized options and all other dependency bytes, and freeze raw response files, images and symbols. Freeze the exact Direct.cs, ControlTrace.cs, Counters.cs and ids.bin hashes in the plan. Require the four cold deployments and formal receipt in the protocol before any reservation.
