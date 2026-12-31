# Closed provider comparison

[Protocol](Protocol.md) · [Caller](Closed.cs) · [Control probes](Checks.cs) · [Oracle and statistics](closed.py) · [Preflight and replay](campaign.py)

This is a separate experiment. The argument and demand are the same for all six arms. The pure read is 3 × id + 1. A held authorization suspends before that arithmetic and before publication. The historical dynamic comparison uses different arithmetic and holds Lookup. Its ratios are ineligible here.

## Independently checked sources

Use a clean b100aeb harness archive with the earlier ServiceFollowup, ServiceLatency, ServiceAttribution and ServiceVariants files. Use the exact seq Quote library from the earlier comparison in SEQ_LIB. Create another isolated b100aeb extraction in CASE/src. Place the four private patches in CASE, check the hashes in the protocol and apply them there in order with patch -F 0 -p1. Supply the seven pinned local packages from Benchmarks/ScoreCapture/packages.json in CASE/out/feed. Use absolute paths, .NET 10.0.302 on Apple Silicon and a fresh output directory.

~~~sh
dir=Benchmarks/ServiceClosed
out="$CASE/out"
mkdir -p "$out/lib" "$out/temp" "$out/home" "$out/packages"
export DOTNET_CLI_HOME="$out/home" TMPDIR="$out/temp/" NUGET_PACKAGES="$out/packages"
export DOTNET_PROCESSOR_COUNT=2 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
dotnet build "$CASE/src/Experiments/ProviderContractChecks" -c Release -m:2 -nr:false \
  --source "$out/feed" -p:NuGetAudit=false -p:EnableSourceControlManagerQueries=false \
  -p:UseSharedCompilation=false --artifacts-path "$out/check"
checks="$out/check/bin/ProviderContractChecks/release"
dotnet "$checks/ProviderContractChecks.dll" --emit-quote "$out/lib/Quoting.dll"
cp "$checks/Monad.Runtime.dll" "$out/lib/"
sh "$dir/build.sh" "$out" "$SEQ_LIB" "$out/lib"
python3 -B "$dir/test_closed.py"
python3 -B "$dir/campaign.py" --work "$out" --pins "$CASE/pins.json"
~~~

The compiler checks the saved revision, fallback on stale or unsupported evidence, generated IL, rebind, observed slots, cancellation and pending cleanup before writing the companion. The pinned companion Quote and runtime have SHA-256 0903fd8657ca2ca18b5a1c7446d79355fb07f3381a4ca728399e5459d5a33519 and 819fda2e6e94f7545aee90724a3b9e8d49bc8606fdbaaca0aad3c9842388771a respectively. Do not load the original seq library under the same assembly name in the same process. The third-party callbacks remain ordinary CLR delegates.

The builder copies the previous clock and the matched C# provider isolation method into scratch. The host records actual authorization, publication, release and result events. The old second work counter is always zero because the arithmetic has no observable effects. Python computes potential demand independently. The three open arms also run an untimed counting delegate and then rebind for every ID. The six arms run 40 probes per deployment and each open arm adds one rebind check. This gives 486 checks and 36 exact full traversals of 2,048 IDs. Timer quantization and absent forced context transfer limit interpretation.

## Reproduction

On a dedicated grant only, supply the manifest SHA-256, shared host lock, active reservation and a fresh destination. The driver rechecks the exact pins before and after the serialized launches. Keep partial rows on failure.

~~~sh
python3 -B "$dir/campaign.py" --work "$out" --pins "$CASE/pins.json" \
  --manifest-sha256 "$PIN_SHA256" --approved-output "$DEST" --lock "$SHARED_LOCK" --hold "$HOLD"
~~~

Offline replay uses only the captured data and pinned harness sources. It performs no service launches.

~~~sh
python3 -B Benchmarks/ServiceClosed/campaign.py --replay "$DEST/evidence.json.gz" --sha256 "$RAW_SHA256"
~~~
