#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")"
dotnet publish server -c Release -m:2 -o client/server --no-self-contained -p:UseAppHost=false
python3 -IB run_tools.py publish
# Protocol tests compare the bundled tools with these checkout builds.
for project in Library RecordRunner RequestHost; do
    dotnet build "../$project" -c Release -m:2 -nr:false -v:q
done
npm ci --prefix client --ignore-scripts --no-audit --no-fund
python3 -IB tests/run_tools.py
node tests/project.cjs
node tests/folderStarters.cjs --published
node tests/consoleSelection.cjs
node tests/consoleRunReplay.cjs
node tests/pinWatch.cjs
node tests/linkedLocations.cjs
node tests/linkedReplay.cjs
node tests/linkedBuildLocations.cjs
node tests/generatedLocations.cjs --published
node tests/linkedBuildReplay.cjs
node tests/bindingWork.cjs
node tests/giveTerminal.cjs
node tests/applicationWire.cjs --published
node tests/applicationReplay.cjs
node tests/retainedActivations.cjs
dotnet build tests/asyncHost -c Release -m:2 -nr:false
node tests/asyncReplay.cjs
python3 -IB tests/http_debug.py --host client/server/tools/GiveHttpDebug.dll
node tests/httpDebug.cjs
node tests/boundCases.cjs
node tests/localRequestProject.cjs
node tests/localRequestDebug.cjs
node tests/localRequestLaunch.cjs
node tests/localReadTable.cjs
node tests/replayReasons.cjs
node tests/replayVisits.cjs
node tests/replayActivations.cjs
node tests/activationLaunch.cjs
node tests/grammar.cjs
node tests/protocol.cjs
node tests/packageRefresh.cjs
node tests/libraryTokens.cjs ../../examples/learn/Temperature
node tests/intelligence.cjs
node tests/text.cjs
node tests/data.cjs
node tests/give.cjs
node tests/giveLanguage.cjs
# The replay fixtures call ./give many times. Reuse the verified payload
# from this build. tests/run_tools.py covers the checkout build fallback.
(
    export GIVE_EDITOR_ROOT="$(pwd -P)/client"
    python3 -IB run_tools.py check
    node tests/giveReplay.cjs --compiler
    node tests/giveReplay.cjs --constants
    node tests/giveReplay.cjs --builders
    node tests/giveReplay.cjs --lines
    node tests/giveReplay.cjs --arrays
    node tests/giveReplay.cjs --folds --published
)
node tests/library.cjs
node tests/libraryMulti.cjs
node tests/libraryOrder.cjs
node tests/libraryGroups.cjs
