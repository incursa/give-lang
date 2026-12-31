#!/bin/sh
# Diagnostic only. Never replace the executable in the measured directory.
set -eu
here=$(cd "$(dirname "$0")" && pwd)
input=$(cd "$1" && pwd)
dest=$2
test "$(uname -sm)" = "Darwin arm64"
test ! -e "${GIVE_LAB_HOLD:-$here/../../../tmp/give-preview/HOLD}"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_PROCESSOR_COUNT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
sdk=$(dotnet --list-sdks | sed -n 's/^10\.0\.302 \[\(.*\)\]$/\1/p')
csc="$sdk/10.0.302/Roslyn/bincore/csc.dll"
test -f "$csc"
python3 -B "$here/verify.py" "$input"
mkdir "$dest"
cp -R "$input" "$dest/jit"
cd "$dest"
mv jit/Latency.dll jit/Reference.dll
cp "$here/Layout.cs.txt" Layout.cs
dotnet "$csc" -nologo -noconfig -nostdlib+ -target:exe -out:jit/Layout.dll -optimize+ \
  -r:jit/System.Private.CoreLib.dll -r:jit/System.Runtime.dll -r:jit/System.Console.dll \
  -r:jit/System.Linq.dll Layout.cs
cp jit/Layout.dll jit/Latency.dll
./jit/Latency > replay.txt
diff -u "$here/full.txt" replay.txt
