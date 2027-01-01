#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/logscan.XXXXXX")
trap 'rm -rf "$work"' EXIT
d=Benchmarks/LogScan
dotnet build "$d" -m:2 -c Release --artifacts-path "$work/build" -v:q >&2
dll="$work/build/bin/LogScan/release/LogScan.dll"
if [ "${1:-}" = "--check" ]; then
    python3 -B "$d/check.py" "$dll" "$work"
else
    dotnet "$dll" "$@"
fi
