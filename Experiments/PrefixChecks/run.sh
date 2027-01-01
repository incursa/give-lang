#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/../.."
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
out="$PWD/tmp/prefix-checks"
mkdir -p "$out/feed"
dotnet build Experiments/PrefixChecks -m:2 -c Release --source "$out/feed" \
    --artifacts-path "$out/build" -o "$out/app" --nologo -v:q >&2
exec dotnet "$out/app/PrefixChecks.dll"
