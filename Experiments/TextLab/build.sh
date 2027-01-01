#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/../.."

dotnet build Experiments/Text/Text.csproj -c Release
host=Experiments/Text/bin/Release/net10.0/Monad.Text.dll
work=tmp/text-lab-build
set -- sort clean unique sort-all reverse hex unhex base64 unbase64 hex-to-base64 base64-to-hex
for name do
    dotnet "$host" build "Experiments/Text/examples/$name.msf" "$work/$name"
done
node Experiments/TextLab/pack.cjs "$work" tmp/text-lab/index.html "$@"
