#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/../.."

dotnet build Experiments/Data/Data.csproj -c Release
host=Experiments/Data/bin/Release/net10.0/Monad.Data.dll
work=tmp/data-lab-build
examples=Experiments/Data/examples
set -- "$examples/quote.msf" "$examples/serial.msf" "$examples/postage.msf" \
    "$examples/inventory.msf" "$examples/hex.msf" Experiments/DataLab/examples/outside.msf
for file do
    name=$(basename "$file" .msf)
    dotnet "$host" build "$file" "$work/$name"
done
node Experiments/DataLab/pack.cjs "$work" tmp/data-lab/index.html "$@"
