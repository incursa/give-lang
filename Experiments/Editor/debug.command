#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/../.."
sh Experiments/Editor/build.sh
dotnet run -c Release --project Experiments/Bcl -- build Experiments/Bcl/sample/brightness.msf tmp/bcl/brightness.msf
if [ -z "${CODE:-}" ]; then
    CODE=code
    if [ -x "/Applications/Visual Studio Code.app/Contents/Resources/app/bin/code" ]; then
        CODE="/Applications/Visual Studio Code.app/Contents/Resources/app/bin/code"
    fi
fi
exec "$CODE" --new-window --extensionDevelopmentPath="$PWD/Experiments/Editor/client" \
    "$PWD/Experiments/Data/examples/postage.msf" "$PWD/Experiments/Data/examples/quote.msf" "$PWD/Experiments/Data/examples/serial.msf" \
    "$PWD/Experiments/Text/examples/sort.msf" "$PWD/tmp/bcl/brightness.msf" "$PWD/Experiments/ComputedCloud/rgb-pack.msf" "$PWD/examples/apps/trip.msf"
