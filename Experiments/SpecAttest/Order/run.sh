#!/usr/bin/env bash
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
if [[ $# -lt 1 || $# -gt 2 || ${1##*/} != Monad.dll || ! -f $1 ]]; then
    echo "Usage: bash $0 PATH/Monad.dll [process-order.msf | --json | --v0-json]" >&2
    exit 1
fi
cli=$(cd "$(dirname "$1")" && pwd)
source=${2:-"$here/../../../examples/typed/process-order.msf"}
scratch=$(mktemp -d "${TMPDIR:-/tmp}/msh-order.XXXXXXXX")
trap 'rm -r -- "$scratch"' EXIT
mkdir "$scratch/empty"
dotnet build "$here/Order.csproj" -c Release --artifacts-path "$scratch/out" \
    -p:CliDir="$cli" -p:RestoreSources="$scratch/empty" -p:NuGetAudit=false --nologo >&2
dotnet "$scratch/out/bin/Order/release/Order.dll" "$source" "$here/process-order.json"
