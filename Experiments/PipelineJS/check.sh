#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# The compiler is needed only to generate the test document.
set -eu
cd "$(dirname "$0")/../.."
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/pipeline-js.XXXXXX")
trap 'rm -rf "$work"' EXIT
dotnet build Experiments/Library -m:2 -c Release --artifacts-path "$work/build" -v:q
compiler="$work/build/bin/Library/release/Monad.Library.dll"
project=Benchmarks/LogScan/LogScan.gv.json
dotnet "$compiler" project-plan "$project" > "$work/log.json"
vectors="${1:-Experiments/RecordBcl/vectors.json}"
node Experiments/PipelineJS/check.cjs "$work/log.json" "$vectors"
node Experiments/PipelineJS/check.cjs "$work/log.json" "$vectors" --wasm
