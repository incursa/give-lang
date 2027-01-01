# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare checked, statically bound JIT and optional Native AOT on Series edits."""
import argparse
from hashlib import sha256
from itertools import product
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory

from check import ROOT, LIB, require, run

HOST = ROOT / "Experiments/NumericHost"
BODY = """
private record Quote { int mode; int row; int divisor; }
private const Series<int> Fees=Push<int>(Push<int>(Start<int>(),3),5);
public int main(Quote q) {
    var revised=Change<int>(Fees,1,120/q.divisor);
    var extra=Push<int>(revised,17);
    var dynamicEdit=Change<int>(Fees,q.row,120/q.divisor);
    var invalid=Change<int>(Fees,2,120/q.divisor);
    return if(q.mode==0){Read<int>(Fees,q.row,-1)}else{
        if(q.mode==1){revised.values[1]}else{
            if(q.mode==2){extra.values[q.row]}else{
                if(q.mode==3){dynamicEdit.values[1]}else{invalid.values[0]}
            }
        }
    };
}
"""


def expected(mode, row, divisor):
    if not -(1 << 31) <= row < 1 << 31:
        return "5,0"
    if mode == 0:
        return "0," + str((3, 5)[row] if row in (0, 1) else -1)
    if not divisor:
        return "2,0"
    changed = (120 // abs(divisor)) * (-1 if divisor < 0 else 1)
    if mode == 1:
        return f"0,{changed}"
    if mode == 2 and 0 <= row <= 2:
        return "0," + str((3, changed, 17)[row])
    if mode == 3 and row in (0, 1):
        return "0,5" if row == 0 else f"0,{changed}"
    return "3,0"


def test(work, native):
    # Scalar plans take a single source unit. Keep the actual generic helpers private.
    series = (ROOT / "Experiments/ArrayExamples/Series.gv").read_text()
    source = work / "Series.gv"
    source.write_text(series.replace("\npublic ", "\nprivate ") + BODY)
    source.with_suffix(".gv.json").write_text(json.dumps({"schema": "give.project.v3", "source": source.name}))
    plan = work / "Series.json"
    plan.write_bytes(run("dotnet", LIB, "project-plan", source))
    kernel = work / "kernel"
    run("dotnet", LIB, "compile-plan", "--target", "cil,wasm", plan, kernel)
    api = json.loads((kernel / "api.json").read_bytes())
    require(api["leaves"] == ["int"] * 3 and api["output"] == "int" and
            api["planSha256"] == sha256(plan.read_bytes()).hexdigest(), "Unexpected Series deployment")

    rows = list(product(range(5), [-2147483648, -1, 0, 1, 2, 3, 2147483647, 2147483648],
                        [-2147483648, -7, 0, 4, 2147483647]))
    rows.extend([(1, 1, 4), (0, 1, 0)])
    payload = "".join(f"{mode},{row},{divisor}\n" for mode, row, divisor in rows).encode()
    oracle = [expected(*row) for row in rows]

    def compare(label, *command):
        results = run(*command, data=payload).decode().splitlines()
        require(len(results) == len(rows), label + " row count")
        for row, want, got in zip(rows, oracle, results):
            require(want == got, f"{label} {row}: wanted {want}, got {got}")
        print("PASS Series", label, len(rows))

    compare("checked", "dotnet", HOST / "bin/Release/net10.0/GiveApp.dll", plan)
    (kernel / "PublishedCells.g.cs").write_text(
        'internal static class PublishedCells { internal const string Unsigned = "0000"; }\n')
    jit = work / "jit"
    run("dotnet", "build", HOST, "-c", "Release", "-m:2", "-nr:false", "-p:KernelDir=" + str(kernel),
        "--artifacts-path", work / "obj", "-o", jit)
    require(sha256((jit / "GiveNumeric.dll").read_bytes()).hexdigest() == api["assemblySha256"] and
            not list(jit.glob("Monad.*")), "Expected a direct static Run call")
    compare("jit", "dotnet", jit / "GiveApp.dll")
    if native:
        out = work / "native"
        run(sys.executable, HOST / "publish.py", plan, "aot", out)
        require(json.loads((out / "api.json").read_bytes()) == api and not list(out.glob("*.dll")),
                "Native deployment identity changed")
        compare("aot", out / "GiveApp")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--aot", action="store_true")
    args = parser.parse_args()
    with TemporaryDirectory() as temp:
        test(Path(temp), args.aot)
