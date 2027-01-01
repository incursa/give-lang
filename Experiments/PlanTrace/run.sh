#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/../.."
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/plan-trace.XXXXXX")
trap 'rm -r "$work"' EXIT

dotnet build -c Release Experiments/Dialogue --nologo -v:q
dotnet Experiments/Library/bin/Release/net10.0/Monad.Library.dll plan \
    Experiments/Dialogue/Rules/Dialogue.msproj.json > "$work/plan.json"
python3 Experiments/PlanTrace/check.py "$work" \
    Experiments/Dialogue/obj/Release/net10.0/MonadSharp/Dialogue.csproj/compiled/api.json \
    Experiments/Dialogue/bin/Release/net10.0/Dialogue.dll

dotnet build -c Release Experiments/ResourcePilot --nologo -v:q
compiler=Experiments/Library/bin/Release/net10.0/Monad.Library.dll
dotnet "$compiler" plan Experiments/ResourcePilot/Rules/Cursors.msproj.json > "$work/cursors.json"
dotnet "$compiler" plan Experiments/PlanTrace/Guarded.msproj.json > "$work/guarded.json"
dotnet "$compiler" build Experiments/PlanTrace/Guarded.msproj.json "$work/guarded"
python3 Experiments/PlanTrace/grouped.py "$work" \
    Experiments/ResourcePilot/obj/Release/net10.0/MonadSharp/ResourcePilot.csproj/compiled/api.json \
    Experiments/ResourcePilot/bin/Release/net10.0/ResourcePilot.dll
