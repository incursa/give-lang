# Calendar candidate admission

[Protocol](Protocol.md) · [Historical verifier](reconstruct.py)

The private workspace W contains the .36 production archive extracted under production, production.patch, and a lab directory holding the mirrored archived inputs at the paths in reconstruct.py. Tree 5833ae9cc62e9903bd6006103e205e43814b5ea4 was verified before modification. The compiler patch changes NumericTarget.cs and NumericTarget.Exclusions.cs under Experiments/Library. The preflight inputs pin the patch, affected sources, compiler, Feed packages, candidate files, command environment, archive hashes, order, and protocols. Check the archive and patch SHA-256 against admission.py before use. Use this recipe only for a separately authorized build in new scratch.

## Build recipe

Use SDK 10.0.302 on the specified arm64 Mac. Place private copies of the seven pinned nupkgs under feed and their extracted packages under packages, both matching Benchmarks/ScoreCapture/packages.json. No remote source. Use fresh home and temp directories under W. The authorized run emitted CSC warning CS1668 during publish because the shell variable LIB pointed to a DLL instead of a search directory. The compiler ignored the invalid search path. Both linker inputs matched their exact pins. The recipe avoids that unused setting.

```sh
set -eu
guard() { test -d "$(dirname "${GIVE_LAB_HOLD:?}")" && test ! -e "$GIVE_LAB_HOLD" || exit 96; }
gate() { guard; "$@"; }
guard
unset LIB
export TMPDIR="$W/temp/" DOTNET_CLI_HOME="$W/home" NUGET_PACKAGES="$W/packages" RestoreSources="$W/feed"
export DOTNET_PROCESSOR_COUNT=2 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=true
export DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true MSBUILDDISABLENODEREUSE=1 NuGetAudit=false UseSharedCompilation=false
cd "$W/production"
gate git apply --check --whitespace=error ../production.patch
gate git apply --whitespace=error ../production.patch
C="$W/lab/candidate"
compiler="$W/compiler/bin/Library/release/Monad.Library.dll"
gate dotnet build Experiments/Library -c Release -m:2 -nr:false -v:q --source "$W/feed" --artifacts-path "$W/compiler" -p:NuGetAudit=false -p:EnableSourceControlManagerQueries=false -p:UseSharedCompilation=false
gate mkdir "$C"
guard
dotnet "$compiler" project-plan Benchmarks/Matched/Give/civil.gv.json > "$C/plan.json"
gate cmp "$W/lab/tmp/matched-delta/b43f9c77455ed04cdb80e77116e45f7b960ef5ac/civil/plan.json" "$C/plan.json"
guard
dotnet "$compiler" project-analyze Benchmarks/Matched/Give/civil.gv.json > "$C/proof.json"
gate dotnet "$compiler" build-pipeline "$C/plan.json" "$C/kernel"
gate dotnet publish "$W/production/Benchmarks/Matched/Host" -c Release -m:2 -nr:false -v:q --source "$W/feed" -p:NuGetAudit=false -p:EnableSourceControlManagerQueries=false -p:UseSharedCompilation=false --artifacts-path "$C/build" -o "$C/aot" -r osx-arm64 --self-contained true -p:RuntimeFrameworkVersion=10.0.16 -p:KernelDir="$C/kernel" -p:PublishAot=true -p:DebugType=None -p:DebugSymbols=false
```

## Admission and acquisition

All paths are private. Set H to this CalendarFollowup directory in the harness checkout. The original binary and symbol hashes identify these specific builds. Differences on a new build require review before admission. Check execution is single-use, followed by a separate freeze. Verify only checks the existing files and receipts. Each invocation requires the external reservation to be absent.

```sh
gate python3 -B "$H/admission.py" "$W/lab"
gate python3 -B "$H/slot.py" freeze "$W/lab"
# Use the reviewed printed digest as PIN.
gate python3 -B "$H/slot.py" verify "$W/lab" "$PIN"
```

Only a separate exclusive grant after semantic clearance allows collect. It requires the lead's external GIVE_LAB_HOLD file, its approved SHA-256 in GIVE_LAB_RESERVATION, the existing shared GIVE_LAB_LOCK path and GIVE_CALENDAR_APPROVED equal to PIN. The collector opens the lock without creating it and holds one nonblocking exclusive flock. It checks the reservation at every launch, preserves separate process records and host snapshots, and refuses an existing capture. It leaves the reservation in place. Never rerun after a failure.

```sh
python3 -B "$H/slot.py" collect "$W/lab" "$PIN"
```
