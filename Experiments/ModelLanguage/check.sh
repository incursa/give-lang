#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Offline from a checkout with .NET 10, Python 3 and Node.
set -eu
cd "$(dirname "$0")/../.."
case "$#/${1:-}" in
    0/|1/--measure) ;;
    *) echo 'Usage: sh Experiments/ModelLanguage/check.sh [--measure]' >&2; exit 2 ;;
esac

lab=Experiments/ModelLanguage
work="$PWD/tmp/give-preview/model-language/work"
cases="$work/cases"
build="$work/build"
mkdir -p "$work"
python3 -B "$lab/standalone.py"
python3 -B "$lab/linked.py"
python3 -B "$lab/lines.py"
python3 -B "$lab/columns.py"
python3 -B "$lab/ranges.py"
python3 -B "$lab/lengths.py"
python3 -B "$lab/folds.py"
python3 -B "$lab/starts.py"
python3 -B "$lab/specialize.py"
python3 -B "$lab/proofs.py"
python3 -B "$lab/inference.py"
python3 -B "$lab/author.py" "$cases"

for project in "$lab/Checks" "$lab/Tool" Experiments/Library Experiments/PlanWasm; do
    dotnet build "$project" --artifacts-path "$build" -m:1 -c Release -v:q -p:NuGetAudit=false
done
give="$build/bin/Library/release/Monad.Library.dll"
python3 -B "$lab/Checks/source_roundtrip.py" "$give" "$build/bin/ModelTool/release/ModelTool.dll"
python3 -B "$lab/record_recovery.py" "$give"
checks="$build/bin/ModelLanguageChecks/release/ModelLanguageChecks.dll"
# The owned profile is a frozen compatibility control. Also exercise the
# current compiler on the two examples that now require the text profile.
dotnet "$give" project-plan --legacy-text examples/invoice/Invoice.gv > "$cases/invoice.json"
for pair in guests-source:learn/GuestList last-scalar:learn/LastScalar first:receivers/First checked:receivers/Checked; do
    dotnet "$give" package --legacy-text "examples/${pair#*:}.gv" > "$cases/${pair%:*}.json"
done
dotnet "$give" project-plan examples/invoice/Invoice.gv > "$cases/Invoice-inline.json"
dotnet "$give" package examples/learn/LastScalar.gv > "$cases/LastScalar-inline.json"
dotnet "$give" package examples/learn/Savings.gv > "$cases/Savings.json"
dotnet "$give" package examples/learn/Unwrap.gv > "$cases/Unwrap.json"
dotnet "$give" package "$lab/examples/Quote.gv" > "$cases/give.json"
dotnet "$give" package "$cases/Quote-edit.gv" > "$cases/give-edit.json"
dotnet "$give" package "$lab/examples/Periods.gv" > "$cases/periods.json"
dotnet "$give" package "$cases/Periods-edit.gv" > "$cases/periods-edit.json"

# Direct.gasm uses a pure host hook inside a private helper. Record whether
# the source path has acquired an equivalent declaration since this study.
cat > "$cases/Pure.gv" <<'GV'
namespace Fees;
pure int Rate(int amount);
public int Double(int amount) { var x = Rate(amount); return x + x; }
GV
if dotnet "$give" package "$cases/Pure.gv" > "$cases/pure.json" 2> "$cases/pure.log"; then
    echo 'NOTE Give now accepts a pure host hook. Revisit the source limitation.'
else
    grep -q 'error MS2002' "$cases/pure.log" || { cat "$cases/pure.log" >&2; exit 1; }
    echo 'Observed Give package limitation for pure imports (MS2002).'
fi

# All model reading, round trips, linking and execution below run without
# the source compiler. Keep the old wrapping consumer in a separate process.
dotnet "$checks" check "$cases" "$lab/examples" "$work/models"
cmp "$work/models/checks.json" "$lab/evidence/checks.json"
dotnet "$checks" roundtrip "$work/models" examples/invoice/Line.gasm
dotnet "$checks" invoice "$work/models/Line.gmb" "$cases/invoice.json"
dotnet "$checks" check-owned "$cases" examples "$work/owned"
dotnet "$checks" check-text "$lab/examples/Words.gasm" "$work/text"
dotnet "$checks" check-format "$lab/examples/Balance.gasm" "$work/format"
dotnet "$checks" check-loops "$lab/examples/Tally.gasm" "$work/loops"
dotnet "$checks" roundtrip-loops "$work/loops" "$cases/Savings.json"
dotnet "$checks" check-views "$lab/examples/Window.gasm" "$work/views"
dotnet "$checks" roundtrip-views "$work/views" "$cases/Unwrap.json"
dotnet "$checks" roundtrip-text "$work/text" "$cases/Invoice-inline.json" "$cases/LastScalar-inline.json"
dotnet "$checks" invoice "$work/models/Line.gmb" "$work/text/Invoice-inline.json"
dotnet "$checks" replay "$lab/examples/Quote.gmb" Api.Fixed 1 - fail > "$work/fixed.json"
dotnet "$checks" replay "$work/models/header.gasm" Api.Live 1 100 fail > "$work/failed.json"
dotnet "$checks" replay "$work/models/constant.json" Api.Live 1 2147483647 9 > "$work/overflow.json"
python3 -B - "$work" <<'PYTEST'
import json
from pathlib import Path
import sys
for name, value, fault, calls, published in [
    ("fixed", 105, None, ["Authorize", "Publish"], 105),
    ("failed", None, "Header", ["Authorize", "Header"], None),
    ("overflow", None, "overflow", ["Authorize"], None),
]:
    data = json.loads((Path(sys.argv[1]) / (name + ".json")).read_text(encoding="utf-8"))
    for mode in ("checkedRun", "proofGuided"):
        observed = data["observed"][mode]
        if observed != dict(result=dict(value=value, fault=fault), calls=calls, attempt=published, published=published):
            raise SystemExit(f"Unexpected {mode} replay for {name}")
PYTEST
dotnet "$build/bin/PlanWasm/release/Monad.PlanWasm.dll" build "$cases/legacy-plan.json" "$work/legacy.wasm"
node "$lab/legacy.cjs" "$work/legacy.wasm"

if [ "${1:-}" = "--measure" ]; then
    for run in 1 2 3; do
        DOTNET_TieredCompilation=0 dotnet "$checks" measure "$cases" "$work/measure$run.json"
    done
fi
echo "PASS checked model language. Evidence in $work"
