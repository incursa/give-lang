# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Source feature tags, scalar execution and legacy condition compatibility."""
import importlib.util
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from indexing import LIBRARY, PREVIEW, check, run, source

TYPES = """
shape Nonzero { int n; requires Check; }
record Item { int n; int spare; }
int Check(int n) { return n; }
"""
DIRECT = "int main(int n){var v=Item(n,1/0); if(v is Nonzero){return 12/n;}else{return 9;}}"
LOCAL = "int main(int n){var ok=(Item(n,1/0) is Nonzero); return if(ok){12/n}else{9};}"
CAPTURED = """
int main(int n) {
    var v=Item(n,1/0);
    var answer=9;
    for(var i=0;i<1;i++){
        var ok=(v is Nonzero);
        if(ok){answer=12/v.n;}
    }
    return answer;
}
"""
CASES = [{"input": str(n), "value": str(result)} for n, result in [(0, 9), (3, 4), (-4, -3)]]


def check_bundles(folder):
    spec = importlib.util.spec_from_file_location("preview", PREVIEW)
    tools = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(tools)
    direct = source(folder, "Direct", TYPES + DIRECT, CASES)
    baseline = run("dotnet", LIBRARY, "project-plan", direct)
    check(baseline == run("dotnet", LIBRARY, "project-plan", "--rebuild-original", direct),
          "bare condition changed its lowering")
    for name, body in [("Local", LOCAL), ("Captured", CAPTURED), ("Unused", DIRECT + " bool Test(Item a){return a is Nonzero;}")]:
        program = source(folder, name, TYPES + body, CASES)
        archive = folder / (name + ".zip")
        run(sys.executable, PREVIEW, "bundle", program, archive)
        run(sys.executable, PREVIEW, "verify", archive)
        with ZipFile(archive) as z:
            check(json.loads(z.read("bundle.json"))["schema"] == "give.bundle.v11", "source marker")
            plan = z.read("plan.json")
            inputs = {k: z.read(k) for k in z.namelist() if k not in ("plan.json", "bundle.json")}
        if name == "Unused":
            check(plan.strip() == baseline.strip(), "dead helper changed the model")
        for version in (6, 8, 9, 10):
            bad = folder / f"{name}-v{version}.zip"
            bad.write_bytes(tools.bundle(program.name, inputs, plan, f"give.bundle.v{version}"))
            run(sys.executable, PREVIEW, "verify", bad, reject="give verify failed")
        for mode in ("--legacy-text", "--rebuild-original"):
            run("dotnet", LIBRARY, "project-plan", mode, program, reject="GV2060")
        run("node", "-e", """
const assert = require('node:assert/strict');
require('./Experiments/PipelineJS/scalar.js');
const model = require('node:fs').readFileSync(0);
for (const proof of [false, true]) {
    const calc = GiveScalar.read(model, {proof});
    for (let n = -32n; n <= 32n; ++n) assert.equal(calc(n), n ? 12n/n : 9n);
}
""", data=plan)
    print("PASS Boolean type tests, old condition, loop capture, dormant helper, twelve mislabeled bundles and JS parity")


if __name__ == "__main__":
    with TemporaryDirectory() as work:
        check_bundles(Path(work))
