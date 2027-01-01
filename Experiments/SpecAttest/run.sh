#!/usr/bin/env bash
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -euo pipefail
cd "$(dirname "$0")"
scratch=$(mktemp -d "${TMPDIR:-/tmp}/msh-serial.XXXXXXXX")
trap 'rm -r -- "$scratch"' EXIT
mkdir "$scratch/empty"
dotnet build SpecAttest.csproj -c Release --artifacts-path "$scratch/out" \
    -p:NuGetAudit=false -p:RestoreSources="$scratch/empty" --nologo
dotnet "$scratch/out/bin/SpecAttest/release/SpecAttest.dll"
