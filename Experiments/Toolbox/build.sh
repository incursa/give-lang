#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/../.."
src=${1:-Experiments/ComputedCloud}
work=tmp/toolbox-build
out=tmp/toolbox/index.html
dotnet build Experiments/Apps/Apps.csproj -c Release --artifacts-path "$work/dotnet"
for name in rgb-pack rgb-unpack permissions-pack permissions-unpack; do
    dotnet "$work/dotnet/bin/Apps/release/Apps.dll" build "$src/$name.msf" "$work/$name"
done
node Experiments/Toolbox/pack.cjs "$work" "$out"
