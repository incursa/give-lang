#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
dotnet build Benchmarks/UTS -c Release -m:1 --artifacts-path tmp/uts-build >&2
exec dotnet tmp/uts-build/bin/UTS/release/UTS.dll "$@"
