#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/../.."
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/widetime.XXXXXXXX")
trap 'rm -rf "$work"' EXIT
trap 'exit 1' HUP INT TERM

export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
mkdir "$work/feed"
build_widetime_project() {
    dotnet build "$1" -c Release -m:1 --nologo -v:q --source "$work/feed" -p:NuGetAudit=false \
        --artifacts-path "$work/artifacts" -o "$2" -p:RulesDir="$work" >&2
}
build_widetime_project Experiments/Library "$work/tool"
if [ "$#" = 1 ] && [ "$1" = --plan ]; then
    dotnet "$work/tool/Monad.Library.dll" plan Experiments/WideTime/Rules/WideTime.msproj.json
    exit 0
fi
dotnet "$work/tool/Monad.Library.dll" build Experiments/HealthPilot/Rules/Health.msproj.json "$work/original" >&2
dotnet "$work/tool/Monad.Library.dll" build Experiments/WideTime/Rules/WideTime.msproj.json "$work/wide" >&2
build_widetime_project Experiments/WideTime "$work/consumer"
dotnet "$work/consumer/WideTime.dll" "$@"
