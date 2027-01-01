#!/bin/bash
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Supply a fresh destination. All deployment and benchmark output stays there.
set -euo pipefail
entry=Batch
if [[ ${1:-} == --single ]]; then
    entry=Single
    shift
fi
: "${1:?Usage: bash run.sh [--single] NEW_DIRECTORY [BVR_EXECUTABLE]}"
if [[ $# -gt 2 ]]; then echo "Unexpected arguments" >&2; exit 1; fi
here=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$here/../.." && pwd)
bcl="$root/Experiments/TypesBcl/Binary"
if [[ $# == 2 ]]; then
    blood=$(cd "$(dirname "$2")" && pwd)/$(basename "$2")
    test -x "$blood"
    sums=${BVR_SUMS:-"$(dirname "$blood")/bench/bvr/sums.tsv"}
    if [[ ! -f "$sums" ]]; then
        echo "Set BVR_SUMS to Blood's bench/bvr/sums.tsv file." >&2
        exit 1
    fi
    export BVR_SUMS="$(cd "$(dirname "$sums")" && pwd)/$(basename "$sums")"
fi
mkdir "$1"
cd "$1"
work=$(pwd -P)
mkdir scratch
export TMPDIR="$work/scratch/" TMP="$work/scratch/" TEMP="$work/scratch/"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_EnableDiagnostics=0 DOTNET_TieredCompilation=0
export UseSharedCompilation=false PYTHONDONTWRITEBYTECODE=1
dotnet build "$root/Experiments/Library" -c Release -m:1 -nr:false -v:q
tool="$root/Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
dotnet "$tool" package --entry "$entry.main" "$here/$entry.gv" \
    "$bcl"/{BitOperations,Endian,TypedEndian,Reinterpret,VarInt}.gv > Batch.json
dotnet "$tool" build-batch Batch.json jit
cp "$here/BatchHost.csproj.in" BatchHost.csproj
if [[ $(uname -s) == Darwin ]]; then
    export LIBRARY_PATH="/opt/homebrew/opt/openssl@3/lib:/opt/homebrew/opt/brotli/lib${LIBRARY_PATH:+:$LIBRARY_PATH}"
fi
DOTNET_PROCESSOR_COUNT=2 dotnet publish BatchHost.csproj -c Release --use-current-runtime \
    -m:1 -nr:false -p:GiveAssembly="$work/jit/GiveBatch.dll" -o "$work/aot" -v:q
cmp jit/GiveBatch.dll obj/Release/net10.0/*/GiveBatch.dll
python3 -IB "$here/fixture.py"
python3 -IB "$here/verify.py" | tee verification.log
if [[ $# == 2 ]]; then
    ln -s "$blood" bvr_blood
    python3 -IB "$here/measure.py" | tee measured.log
fi
echo "Outputs are in $work"
