#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/../.."
out=tmp/plan-browser
mkdir -p "$out"

dotnet build Experiments/Library/Library.csproj -c Release -m:1
dotnet build Experiments/PlanWasm -c Release -m:1
dotnet build Experiments/PlanRunner -c Release -m:1
compiler=Experiments/Library/bin/Release/net10.0/Monad.Library.dll
wasm=Experiments/PlanWasm/bin/Release/net10.0/Monad.PlanWasm.dll

build_plan() {
    dotnet "$compiler" plan "$2" > "$out/$1.json"
    dotnet "$wasm" build "$out/$1.json" "$out/$1.wasm"
}
build_plan stock Experiments/Preview/Stock/Rules/Stock.msproj.json
build_plan dialogue Experiments/Dialogue/Rules/Dialogue.msproj.json
build_plan checks Experiments/PlanBrowser/Rules/Checks.msproj.json
runner=Experiments/PlanRunner/bin/Release/net10.0/PlanRunner.dll
dotnet "$runner" test
dotnet "$runner" author-text > "$out/words.json"
dotnet "$wasm" build "$out/words.json" "$out/words.wasm"
node Experiments/PlanBrowser/check.cjs "$@"
node Experiments/PlanBrowser/checkLines.cjs --model "$@"
