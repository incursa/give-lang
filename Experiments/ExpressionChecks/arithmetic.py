# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Independent rational rounding, operator obligations and source-version controls."""
from fractions import Fraction
import importlib.util
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from block_models import HOST
from indexing import HERE, ROOT, LIBRARY, TOOL, PREVIEW, check, run, source

LOW, HIGH = -2147483648, 2147483647
PENNY = ROOT / "examples/learn/Penny.gv"


def outcome(value):
    return (str(value), None) if LOW <= value <= HIGH else (None, "Overflow")


def sample():
    # Model construction rounds once for every division. A subsequent
    # sum or difference must fit independently of the final result.
    values = [LOW, LOW+1, LOW//2-1, LOW//2, *range(-32, 33), HIGH//2, HIGH//2+1, HIGH-1, HIGH]
    for x in values:
        half = round(Fraction(x, 2))
        expected = (None, "Overflow") if 2*x not in range(LOW, HIGH+1) else outcome(x-2*half)
        yield "main", [x], expected
        for y in [LOW, LOW+1, -13, -7, -4, -3, -2, -1, 0, 1, 2, 3, 4, 7, 13, HIGH-1, HIGH]:
            yield "Divide", [x, y], outcome(round(Fraction(x, y))) if y else (None, "DivisionByZero")
            yield "Plus", [x, y], outcome(x+y)


def model(folder):
    case = source(folder, "Prices", PENNY.read_text() + """
public int Plus(int a,int b){return (Cents(a)+Cents(b)).units;}
public int Divide(int a,int b){return (Cents(a)/b).units;}
""")
    package, gasm, gmb, replay, again = [folder / ("system." + suffix)
                                         for suffix in ("json", "gasm", "gmb", "back.json", "back.gmb")]
    package.write_bytes(run("dotnet", LIBRARY, "package", case))
    doc = json.loads(package.read_bytes())
    check(doc["schema"] == "give.entries.v3" and sorted(doc["exports"]) ==
          ["Penny.Divide", "Penny.Plus", "Penny.main"], "operator became a host route")
    for before, after in ((package, gasm), (gasm, gmb), (gmb, replay), (replay, again)):
        run("dotnet", TOOL, "owned", before, after)
    check(replay.read_bytes().strip() == package.read_bytes().strip() and again.read_bytes() == gmb.read_bytes(),
          "operator package changed in transit")
    assembly = gasm.read_text()
    for op, second in (("Addition", "field units(%2)"), ("Division", "copy(%2)")):
        body = assembly.split("private Penny.Cents.op_" + op + "(", 1)[1].split("\nend", 1)[0].splitlines()
        check(body[1:3] == ["  %3: i32 = field units(%1)", "  %4: i32 = " + second], "serialized operands")
        check("after (%3, %4)" in body[3], "missing operand obligations")
    rows = list(sample())
    requests = "".join(json.dumps(dict(entry="Penny."+name, id=str(i), args=list(map(str,args)))) + "\n"
                       for i, (name,args,_) in enumerate(rows)).encode()
    for opts in (["--checked"], []):
        received = [json.loads(line) for line in run("dotnet", HOST, "--serve", replay, "--workers", "4",
                                                     *opts, data=requests).splitlines()]
        check(len(received) == len(rows) and len({r["id"] for r in received}) == len(rows), "missing price")
        for row in received:
            name, args, expected = rows[int(row["id"])]
            check((row["value"], row["failure"]) == expected and not row["calls"] and row["publication"] is None,
                  (name, args, expected, row))
    print("PASS", len(rows), "rational rounding and checked sum requests per mode, owned model, independent gates")


def packages(folder):
    spec = importlib.util.spec_from_file_location("preview", PREVIEW)
    tools = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(tools)
    dormant = source(folder, "Dormant", """
record Amount { int value;
    public static Amount operator +(Amount a,Amount b){ return a; }
}
int main(int n){return n;}
""", [{"input":"3","value":"3"}])
    plain = source(folder, "Plain", "int main(int n){return n;}")
    check(run("dotnet", LIBRARY, "project-plan", dormant) == run("dotnet", LIBRARY, "project-plan", plain),
          "operator definition made an unused body reachable")
    for program in (PENNY, dormant):
        bundle = folder / (program.name + ".zip")
        run(sys.executable, PREVIEW, "bundle", program, bundle)
        run(sys.executable, PREVIEW, "verify", bundle)
        with ZipFile(bundle) as z:
            check(json.loads(z.read("bundle.json"))["schema"] == "give.bundle.v9", "old source marker")
            plan = z.read("plan.json")
            inputs = {k:z.read(k) for k in z.namelist() if k not in ("plan.json","bundle.json")}
        for old in ("give.bundle.v6","give.bundle.v8"):
            bad = folder / (program.name + old + ".zip")
            bad.write_bytes(tools.bundle(program.name, inputs, plan, old))
            run(sys.executable, PREVIEW, "verify", bad, reject="give verify failed")
        run("dotnet", LIBRARY, "project-plan", "--rebuild-original", program, reject="GV2053")
        run(sys.executable, PREVIEW, "bundle", "--legacy-text", program, folder / "old.zip", reject="give bundle failed")
        check(not (folder / "old.zip").exists(), "invalid build left files")
    print("PASS v9 source, four mislabeled bundles, dormant definition, old lowering rejected")


def javascript(folder):
    forward = source(folder, "Forward", """
record Cents {int amount;public static Cents operator +(Cents a,Cents b){return a;}}
record Bill {Cents cost;int unrelated;}
int main(int n) {
    var a=Bill(Cents(3),1/0);
    var b=Bill(Cents(n+1),1/0);
    if(n==0){return 0;}
    return (a.cost+b.cost).amount;
}
""")
    plans = []
    for program in (PENNY, forward):
        plan = folder / (program.name + ".plan")
        plan.write_bytes(run("dotnet", LIBRARY, "project-plan", program))
        plans.append(plan)
    print(run("node", HERE / "arithmetic.cjs", *plans).decode(),end="")


if __name__ == "__main__":
    with TemporaryDirectory() as temp:
        model(Path(temp))
        javascript(Path(temp))
        packages(Path(temp))
