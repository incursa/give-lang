#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/../.."

mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/recovery-pilot.XXXXXX")
trap 'rm -r "$work"' EXIT
trap 'exit 1' HUP INT TERM

pilot=Experiments/RecoveryPilot
dotnet build -c Release Experiments/Library --artifacts-path "$work/build" --nologo -v:q
dotnet "$work/build/bin/Library/release/Monad.Library.dll" build Experiments/WritePilot/Dispatch.msproj.json "$work/plan"
dotnet build -c Release "$pilot" --artifacts-path "$work/build" -p:PlanDir="$work/plan" --nologo -v:q

app="$work/build/bin/RecoveryPilot/release/RecoveryPilot.dll"
mkdir "${app%/*}/spool"
dotnet "$app" exercise
