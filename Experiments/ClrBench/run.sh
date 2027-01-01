#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/../.."
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/clrbench.XXXXXXXX")
trap 'rm -rf "$work"' EXIT
trap 'exit 1' HUP INT TERM

# All inputs come from this checkout and the installed .NET SDK.
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
mkdir "$work/feed"
build_clrbench_project() {
    project=$1
    output=$2
    shift 2
    dotnet build "$project" -c Release --nologo -v:q --source "$work/feed" -p:NuGetAudit=false \
        --artifacts-path "$work/artifacts" -o "$output" "$@" >&2
}
printf 'SDK %s\n' "$(dotnet --version)"
build_clrbench_project Experiments/Library "$work/tool"
dotnet "$work/tool/Monad.Library.dll" build Experiments/ClrBench/Baseline.msproj.json "$work/lib" >&2
build_clrbench_project Experiments/ClrBench "$work/bench" -p:BaselineDir="$work/lib"
dotnet "$work/bench/ClrBench.dll" "$@"
