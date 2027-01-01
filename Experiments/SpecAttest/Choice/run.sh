#!/usr/bin/env bash
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
if [[ $# -lt 1 || $# -gt 2 || $1 != /* || ! -f $1 || (${2:-} != '' && $2 != --self-test) ]]; then
    echo "Usage: bash $0 /absolute/path/to/Monad.dll [--self-test]" >&2
    exit 2
fi
mkdir -p "$here/../../../tmp"
scratch=$(mktemp -d "$here/../../../tmp/choice.XXXXXXXX")
trap 'rm -r -- "$scratch"' EXIT
mkdir "$scratch/empty"
dotnet build "$here/Choice.csproj" -c Release --artifacts-path "$scratch/out" \
    -p:NuGetAudit=false -p:RestoreSources="$scratch/empty" --nologo >&2
cd "$scratch"
dotnet "$scratch/out/bin/Choice/release/Choice.dll" "$@"
