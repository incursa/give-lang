# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""A two-stage experiment using the ordinary checked host, not a new source reader."""
import argparse
import base64
import json
import re
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
EXP = HERE.parent
sys.path.insert(0, str(EXP / "FastId"))
from compare import SOURCE, oracle, require, run
from library import DLL, HOST, LIB, LIBRARIES, SCALARS, check, pin, record_cases

LAB = EXP / "LanguageLab"
EXAMPLES = LAB / "examples"
CODEC = LIB / "Codec.gv"
BUILDER = HERE / "Reverse.gv"
ROUTE = "Incursa.Ids.Letters"


def package(path, *sources, root=None, record=False):
    options = ["--record-entry" if record else "--entry", root] if root else []
    path.write_bytes(run("dotnet", DLL, "package", *options, *sources))
    return path


def activities(path):
    model = json.loads(path.read_bytes())
    return {e["name"]: [s["activity"] for s in e["plan"]["steps"]]
            for b in model["bodies"] for e in b["exports"]}


def execute(path, requests, visits, calls=4096):
    payload = "".join(json.dumps(dict(id=str(i), entry=name, args=args)) + "\n"
                      for i, (name, args) in enumerate(requests))
    out = run("dotnet", HOST, "--serve", path, "--checked", "--iteration-limit", str(visits),
              "--call-limit", str(calls), data=payload.encode())
    rows = [json.loads(line) for line in out.splitlines()]
    require([row["id"] for row in rows] == [str(i) for i in range(len(requests))], rows)
    for row in rows:
        require(not row["calls"] and row["publication"] is None, row)
    return rows


def evaluate(path, visits=4096, failure=None):
    # Only the closed trusted fixtures below. The host separately reads and
    # verifies the complete package without any provider bindings.
    doc = json.loads(path.read_bytes())
    names = doc["exports"]
    plans = activities(path)
    require(all(a["effect"] == "pure" and a["resource"] is None
                for body in plans.values() for a in body), "External effect in initializer")
    require(all(a["form"] != "argument" for name in names for a in plans[name]), "Open initializer")
    rows = execute(path, [(name, []) for name in names], visits)
    if failure:
        require(any(row["failure"] == failure for row in rows)
                and all(row["failure"] in (None, failure) for row in rows), (failure, rows))
        return
    for name, row in zip(names, rows):
        require(row["failure"] is None, (name, row))
    return {name: row["value"] for name, row in zip(names, rows)}


def prices(d):
    source = (HERE / "Prices.gvx").read_text()

    def compile_lab(code):
        path = d / "Store.gvx"
        path.write_text(code)
        plan = d / "Store.json"
        plan.write_bytes(run("dotnet", LAB / "bin/Release/net10.0/LanguageLab.dll", "plan",
                             "Store", path, EXAMPLES / "Pairs.gvx", EXAMPLES / "Pricing.gvx"))
        return plan

    values = evaluate(compile_lab(source), visits=0)
    require(values == {"Store.Price": "375", "Store.Surcharge": "50", "Store.Currency": "USD"}, values)
    evaluate(compile_lab(source.replace("Totals(items), 0", "Totals(items), 1")), failure="DivisionByZero")
    evaluate(compile_lab(source.replace("Line(3, 125)", "Line(-1, 125)")), failure="Contract")
    evaluate(compile_lab(source.replace("Line(3, 125)", "Line(2147483647, 2)")), failure="Overflow")
    # Materialize only the observed int and string results in a separate program.
    source = d / "Menu.gv"
    source.write_text(f'''namespace Menu;
private const int Price = {int(values["Store.Price"])};
private const int Surcharge = {int(values["Store.Surcharge"])};
private const string Currency = {json.dumps(values["Store.Currency"])};
public string Quote(bool extra) {{
    var total = if (extra) {{ Price + Surcharge }} else {{ Price }};
    return $"{{total}} {{Currency}}";
}}
''')
    app = package(d / "Menu.json", source)
    ops = [a["name"] for body in activities(app).values() for a in body]
    require(not any(op in ("Div", "Mul", "Require") or op.startswith("call.Store.") for op in ops), ops)
    # Named constants in this retained profile are still charged as calls.
    requests = [("Menu.Quote", [False]), ("Menu.Quote", [True])]
    results = execute(app, requests, 0, calls=3)
    require([r["value"] for r in results] == ["375 USD", "425 USD"], results)
    limited = execute(app, requests, 0, calls=2)
    require(limited[0]["value"] == "375 USD" and limited[1]["failure"] == "CallLimit", limited)
    print("PASS generic Line, Fee, int and string. Dormant failure, selected failure, validator and overflow.")


def reverse(d):
    def make(codec):
        return package(d / "Build.json", codec, BUILDER, root=ROUTE)

    plan = make(CODEC)
    result = evaluate(plan, visits=107)
    table = base64.b64decode(result[ROUTE], validate=True)
    evaluate(plan, visits=106, failure="IterationLimit")
    original = CODEC.read_text()
    edited = d / "Codec.gv"
    for replacement in ("AA", "AI", "AU", "A?", "A"):
        edited.write_text(original.replace("ABCD", replacement + "CD"))
        evaluate(make(edited), failure="Contract")
    edited.write_text(original.replace("ABCD", "BACD"))
    changed = base64.b64decode(evaluate(make(edited))[ROUTE], validate=True)
    require(changed == table[1::-1] + table[2:] and changed != table, changed)
    require(evaluate(make(CODEC)) == result, "Stale alphabet after repair")
    print("PASS derived A-Z bytes", table.hex().upper(), "plus reorder, repair, five invalid alphabets and quota")
    return table


def fastid(d, table, types, *, binary):
    template = (SCALARS / "table/Parse.gv").read_text()
    # Swap out the old initializer without using its contents as input.
    template, count = re.subn(r'var letters = Unhex\("[0-9a-fA-F]+"\);', "var letters = Frozen;", template)
    require(count == 1, "Review the lookup in the FastId table example")
    # The original text adapter is a control. The new representation keeps
    # arbitrary octets, including FF, and uses ordinary byte indexing.
    if binary:
        initializer = f'bytes Frozen = Unhex("{table.hex()}")'
        template = template.replace('spelling = $"{spelling}{c}";', 'spelling = spelling + c;')
    else:
        literal = json.dumps("".join(map(chr, table)), ensure_ascii=True)
        initializer = f"string Frozen = {literal}"
        template = template.replace("var digit = letters[", "var digit = (int)letters[")
    source = template.replace("public record ParsedId", f"private const {initializer};\n\npublic record ParsedId")
    parser = d / "Parse.gv"
    parser.write_text(source)
    app = [LIB / "Codec.gv", parser, LIB / "Generation.gv"]
    parts = [part for files in LIBRARIES.values() for part in files]
    path = package(d / "Ids.json", *parts, *app, root="Incursa.Ids.TryDecode", record=True)
    bodies = activities(path)
    require(not any(name in bodies for name in (ROUTE, "Incursa.Ids.Positions", "Incursa.Ids.Insert")), bodies.keys())
    ops = [a for body in bodies.values() for a in body]
    require(not any(a["name"] in ("Unhex", "ReplaceByte", "ConcatBytes") for a in ops), "Runtime table build")
    if binary:
        require([base64.b64decode(a["bytes"]) for a in ops if a["name"] == "Bytes"] == [table],
                "Expected one immutable table")
        require(not any(a["name"] == "CodePointAt" for a in ops), "Unexpected scalar table traversal")
    else:
        require(sum(a.get("text") == "".join(map(chr, table)) for a in ops) == 1, "Expected one frozen table")
    req = [("Incursa.Ids.TryDecode", [s]) for s in ("FZZZZZZZZZZZZ", "80", "U", "O", "i", "l", "a\n")]
    rows = execute(path, req, 77)
    require([(r["value"]["fields"]["ok"], r["value"]["fields"]["value"]) for r in rows] ==
            [(True, "-1"), (True, "2"), (False, "0"), (True, "0"), (True, "1"), (True, "1"), (True, "16777472")], rows)
    print("PASS one", "byte table" if binary else "string", "without runtime construction in TryDecode")
    if types:
        cases = oracle(d / "oracle", types.resolve())
        digits = run("dotnet", d / "oracle/bin/Release/net10.0/Oracle.dll", "--digits")
        extra = list(record_cases(json.loads(line) for line in digits.splitlines()))
        modules = pin(d, LIBRARIES)
        value = table if binary else None
        check(d, app, "full", cases, modules, parts, False, False, table=value)
        check(d, app, "records", list(record_cases(cases)) + extra, modules, parts, True, False, table=value)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--types", type=Path, help="Also replay the pinned Incursa.Types comparison")
    args = parser.parse_args()
    for project in ("Library", "RequestHost", "LanguageLab", "ModelLanguage/Tool"):
        subprocess.run(["dotnet", "build", EXP / project, "-c", "Release", "-nr:false", "-v:q"],
                       check=True, timeout=180)
    with TemporaryDirectory() as temp:
        d = Path(temp)
        prices(d)
        table = reverse(d)
        for binary in (False,True):
            folder = d / ("octets" if binary else "text")
            folder.mkdir()
            fastid(folder, table, args.types if binary else None, binary=binary)
        # Compare to the historical table only after building the actual client.
        require(f'Unhex("{table.hex().upper()}")' in (SCALARS / "table/Parse.gv").read_text(),
                "Computed bytes differ from the historical FastId table")


if __name__ == "__main__":
    main()
