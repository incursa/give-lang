#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/../.."
dotnet build -c Release Experiments/Apps/Apps.csproj
host=Experiments/Apps/bin/Release/net10.0/Apps.dll
out=tmp/apps
set --
for name in trip trip-serial slow-quote shared-quote calculator quote dashboard dashboard-serial; do
    source="examples/apps/$name.msf"
    dotnet "$host" build "$source" "$out/$name"
    set -- "$@" "$source"
done
dotnet "$host" gallery "$out/index.html" "$@"
