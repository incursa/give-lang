#!/bin/sh
set -eu
here=$(cd "$(dirname "$0")" && pwd)
work=$1
dest=$2
mkdir -p "$dest"
sdk=$(dotnet --list-sdks | sed -n 's/^10\.0\.302 \[\(.*\)\]$/\1\/10.0.302/p')
test -n "$sdk"
export DOTNET_PROCESSOR_COUNT=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
set --
for ref in "$sdk"/../../packs/Microsoft.NETCore.App.Ref/10.0.*/ref/net10.0/*.dll; do
    set -- "$@" "-r:$ref"
done
dotnet "$sdk/Roslyn/bincore/csc.dll" -nologo -nullable:enable -warnaserror -out:"$dest/Inspect.dll" "$@" "$here/Inspect.cs"
for key in 82371e0 324ab82; do
    dotnet exec --runtimeconfig "$sdk/Roslyn/bincore/csc.runtimeconfig.json" "$dest/Inspect.dll" \
        "$work/$key/Quote/jit" > "$dest/$key.json"
done
