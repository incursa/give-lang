#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Run inside a fresh copy. These checks require a native toolchain and desktop VS Code.
set -eu
cd "$(dirname "$0")/../.."
mkdir -p tmp
report=$(mktemp -d "$PWD/tmp/give-release.XXXXXXXX")
printf 'Release artifacts in %s\n' "$report"
export MSBUILDDISABLENODEREUSE=1

sh Experiments/Architecture/check.sh
# The reference is a separate, optional local Git checkout. A normal
# release verifies the Give libraries without reading a neighboring project.
if [ -n "${GIVE_TYPES_REFERENCE:-}" ]; then
    python3 -B Experiments/FastId/rewrite.py --deploy --types "$GIVE_TYPES_REFERENCE"
    python3 -B Experiments/FastId/library.py --types "$GIVE_TYPES_REFERENCE"
    python3 -B Experiments/FastId/seventh.py --types "$GIVE_TYPES_REFERENCE"
    python3 -B Experiments/FastId/shared.py --types "$GIVE_TYPES_REFERENCE"
    python3 -B Experiments/FastId/array.py --types "$GIVE_TYPES_REFERENCE"
    python3 -B Experiments/FastId/dictionary.py --types "$GIVE_TYPES_REFERENCE"
    python3 -B Experiments/FastId/frozen.py --types "$GIVE_TYPES_REFERENCE"
    python3 -B Experiments/FastId/inferred.py --evidence "$report/inferred"
    python3 -B Experiments/FastId/proofs.py --types "$GIVE_TYPES_REFERENCE" --evidence "$report/proofs"
fi
python3 -B Benchmarks/LoweringAudit/audit.py Experiments/Library/bin/Release/net10.0/Monad.Library.dll > "$report/lowerings.json"
python3 -B Experiments/NumericHost/check.py --aot
python3 -B Experiments/NumericHost/fixed_edits.py --aot
python3 -B Experiments/NumericHost/frozen.py --aot
python3 -B Experiments/NumericHost/dictionary.py --aot
node Experiments/NumericWasmChecks/dictionary.cjs "$report/edited-dictionaries" --aot
python3 -B Experiments/ConstantCollections/Clr/check.py --aot
python3 -B Experiments/DeveloperPreview/artifacts.py > "$report/numeric-current.json"
for source in examples/learn/*.gv examples/learn/Shop/*.gv examples/invoice/*.gv examples/receivers/*.gv; do
    ./give test "$source"
done
sh Experiments/Editor/build.sh
dotnet build Experiments/Apps -c Release -m:2 -v:q
dotnet build Experiments/Data -c Release -m:2 -v:q
host=Experiments/Apps/bin/Release/net10.0/Apps.dll
node Experiments/Editor/tests/origins.cjs "$host" Experiments/Bcl/bin/Release/net10.0/Bcl.dll
node Experiments/Editor/tests/dataTrace.cjs Experiments/Data/bin/Release/net10.0/Monad.Data.dll
node Experiments/Editor/tests/live.cjs
node Experiments/Editor/tests/debugState.cjs "$host"
node Experiments/Editor/tests/debugAdapter.cjs "$host"
python3 -B Experiments/DebugChecks/verify.py "$host"
sh Experiments/Editor/tests/host.sh
sh Experiments/Editor/tests/preview.sh
sh Experiments/Editor/tests/localRequestDesktop.sh
sh Experiments/LanguageLab/editor.sh --test
python3 -B Benchmarks/Preview/report.py "$report/scorecard.html" --json "$report/scorecard.json"
python3 -B Benchmarks/Preview/report.py "$report/integrated.html" --json "$report/integrated.json" --evidence Benchmarks/Preview/release-evidence
python3 -B Benchmarks/Preview/release_repeat.py > "$report/release-repeat.json"
python3 -B Benchmarks/Preview/period_pair.py > "$report/period.json"
python3 -B Benchmarks/Preview/diagnostics.py --json "$report/diagnostics.json"
python3 -B Benchmarks/CilLimits/run.py --verify Benchmarks/CilLimits/evidence.json.gz > "$report/conditional.txt"
python3 -B Benchmarks/Matched/report.py archived --output "$report/numeric.json"
python3 -B Benchmarks/Matched/replay_bridge.py > "$report/numeric-bridge.json"
python3 -B Benchmarks/MatchedView/build.py "$report/numeric.html" --archive
delta=Benchmarks/MatchedDelta
python3 -B "$delta/view.py" "$delta/evidence.json.gz" "$report/numeric-comparison.html" --stages "$delta/control.json.gz" "$delta/proof.json.gz"
python3 -B "$delta/confirm.py" "$delta/proof.json.gz" "$delta/confirmation.json.gz" > "$report/numeric-confirmation.txt"
python3 -B Benchmarks/MatchedNext/report.py --output "$report/streams"
python3 -B Benchmarks/MatchedNext/Service/results.py --output "$report/quotes"
python3 -B Benchmarks/MatchedNext/Shape/analyze.py > "$report/async-shape.json"
python3 -B Benchmarks/Preview/survey.py --json "$report/survey.json"
python3 -B Benchmarks/Preview/survey_repeat.py --json "$report/survey-repeat.json"
if [ "${GIVE_TEST_BROWSER:-}" = 1 ]; then
    sh Experiments/PlanBrowser/run.sh --browser
    node Experiments/PlanViewer/check.cjs
    node Benchmarks/MatchedView/browser.cjs "$report/numeric.html" "$report/numeric"
    node "$delta/browser.cjs" "$report/numeric-comparison.html"
    node Benchmarks/Preview/browser.cjs "$report/integrated.html" "$report/integrated"
    node Benchmarks/Preview/browser.cjs "$report/scorecard.html" "$report/screens"
else
    sh Experiments/PlanBrowser/run.sh
fi
printf 'PASS integrated Give Developer Preview · %s\n' "$report/integrated.html"
