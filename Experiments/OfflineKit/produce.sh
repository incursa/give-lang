#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Maintainers only. Run from a disposable product copy with cached official packs.
set -eu
here=$(CDPATH= cd "$(dirname "$0")" && pwd -P)
[ "$#" -eq 2 ] && [ "$(uname -sm)" = "Darwin arm64" ] || {
    echo 'Usage on Apple silicon: sh produce.sh base|native WORK_DIRECTORY' >&2
    exit 2
}
mkdir -p "$2"
work=$(CDPATH= cd "$2" && pwd -P)
cd "$here"
mkdir -p "$work/tmp" "$work/home" "$work/feed"
export TMPDIR="$work/tmp" TMP="$work/tmp" TEMP="$work/tmp"
export DOTNET_CLI_HOME="$work/home" NUGET_PACKAGES="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
export DOTNET_PROCESSOR_COUNT=1 UseSharedCompilation=false MSBUILDDISABLENODEREUSE=1
export DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_CLI_TELEMETRY_OPTOUT=1 NuGetAudit=false
base="$work/Give Mac"
case "$1" in
    base)
        folder="$base"
        archive="$work/Give-Mac-arm64.zip"
        [ ! -e "$folder" ] && [ ! -e "$archive" ] || exit 1
        # A prior editor build may have portable PDB paths in the shared
        # obj directory. Keep one isolated RID graph for both kit programs.
        for project in Tool Player; do
            dotnet restore "$project" --source "$work/feed" -r osx-arm64 -p:SelfContained=true \
                --artifacts-path "$work/cli" --disable-parallel -m:1 -nr:false
            dotnet publish "$project" -c Release -r osx-arm64 --self-contained true --no-restore \
                --artifacts-path "$work/cli" -m:1 -nr:false -p:DebugType=None -o "$work/pub/$project"
        done
        runtime=$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["runtimeOptions"]["includedFrameworks"][0]["version"])' "$work/pub/Tool/give.runtimeconfig.json")
        python3 -B assemble.py "$work/pub" "$NUGET_PACKAGES/microsoft.netcore.app.runtime.osx-arm64/$runtime" "$folder"
        ;;
    native)
        folder="$work/Give Native"
        archive="$work/Give-Native-arm64.zip"
        [ ! -e "$folder" ] && [ ! -e "$archive" ] && [ -x "$base/give" ] || exit 1
        # Build the two-signed-cell host once against a sample library.
        # native.py excludes the sample from the kit.
        mkdir "$work/profile" "$work/kernel"
        "$base/give" cil Starter/Price.gv "$work/kernel/GiveNumeric.dll"
        echo 'internal static class PublishedCells { internal const string Unsigned = "00"; }' > "$work/kernel/PublishedCells.g.cs"
        echo '{"sdk":{"version":"10.0.101","rollForward":"disable"}}' > "$work/profile/global.json"
        (
            cd "$work/profile"
            dotnet publish "$here/../NumericHost/NumericHost.csproj" -c Release -r osx-arm64 \
                --self-contained true --use-current-runtime -m:1 -nr:false -p:IlcSingleThreaded=true \
                -p:PublishAot=true -p:NativeDebugSymbols=false -p:DebugType=None -p:StripSymbols=false \
                -p:KernelDir="$work/kernel" --artifacts-path "$work/obj" -o "$work/probe" --source "$work/feed"
            # PublishAot belongs to the closed executable project. Its linker
            # checks reachable code, including the shared execution libraries.
            dotnet publish "$here/ConsolePlayer" -c Release -r osx-arm64 \
                --self-contained true --use-current-runtime -m:1 -nr:false -p:IlcSingleThreaded=true \
                -p:NativeDebugSymbols=false -p:DebugType=None -p:StripSymbols=false \
                --artifacts-path "$work/console" -o "$work/console-probe" --source "$work/feed"
        )
        python3 -B native.py "$base" "$work/obj" "$NUGET_PACKAGES" "$folder" "$work/console"
        ;;
    *) exit 2 ;;
esac
ditto -c -k --norsrc --noextattr --keepParent "$folder" "$archive"
python3 -Bu verify.py "$archive"
shasum -a 256 "$archive"
