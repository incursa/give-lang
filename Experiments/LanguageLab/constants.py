# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Closed generic constant trials. Run with python3 -B Experiments/LanguageLab/constants.py."""
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from check import LAB, ROOT, TOOL, lab, require, run, sample, serve, trial


APP = sample("FrozenPrices")
PAIRS = sample("Pairs")
PRICING = sample("Pricing")
FILES = (APP, PAIRS, PRICING)
SOURCE = APP.read_text()
ROWS = [("Price", [], 375), ("Surcharge", [], 50), ("LazyPrice", [], 375),
        ("Currency", [], "USD"), ("Quantity", [], 3)]


def snapshot(folder):
    saved, bindings = trial(folder, "Store", *FILES, literals=True)
    normal = saved.read_bytes()
    calls = [b for b in bindings if b.get("generic")]
    totals = [b for b in calls if b["generic"] == "Store.Totals"]
    require({(b["argument"], b["inferred"]) for b in totals} ==
            {("Pricing.Line", True), ("Pricing.Line", False), ("Pricing.Fee", True)}, totals)
    require({b["constraint"] for b in totals} == {"Pricing.Priced"}, totals)
    require(len({b["target"] for b in totals}) == 2 and
            len({b["target"] for b in totals if b["argument"] == "Pricing.Line"}) == 1, totals)
    require(any(b["argument"] == "Pairs.Pair<Pricing.Line>" for b in calls), calls)
    constants = {b["constant"]: b["target"] for b in bindings if "constant" in b}
    source = (folder / "Store.gv").read_text()
    require(len(constants) == source.count("private const ") == 5 and
            all(b["target"] + "(" in source for b in calls), source)
    model = json.loads(normal)
    require(model["exports"] == sorted("Store." + name for name, _, _ in ROWS), model["exports"])
    bodies = {e["name"]: [s["activity"]["name"] for s in e["plan"]["steps"]]
              for b in model["bodies"] for e in b["exports"]}
    frozen = {"Store." + name for name in constants.values()}
    require(set(bodies) == set(model["exports"]) | frozen, bodies)
    require(all(set(bodies[key]) <= {"Record", "Const", "Text"} for key in frozen), bodies)
    require(bodies["Store." + constants["Store.Basket"]].count("Record") == 4, bodies)
    serve("Store", saved, ROWS)
    return normal


def mutations(folder, normal):
    app = folder / APP.name
    pricing = folder / PRICING.name
    files = (app, PAIRS, pricing)
    pricing.write_text(PRICING.read_text())
    for before, after, code in [
        ("where T : Priced ", "", "LAB230"),
        ("where T : Priced", "where T : Line", "LAB205"),
        ("Totals<Line>", "Totals<Fee>", "LAB221"),
        ("Fee(0), Fee(50)", "Estimate(0), Estimate(50)", "LAB210"),
        ("Fee(0)", "Estimate(0)", "LAB235"),
        ("return Charges.", "return Charges().", "LAB225"),
        ("const int Projection", "const string Projection", "LAB221"),
        ("Line(1, 50)", "Line(1, 1 / 0)", "GV2015: Invalid constant"),
        ("Line(1, 50)", "Line(1, -1)", "GV2015: Invalid constant"),
    ]:
        app.write_text(SOURCE.replace(before, after, 1))
        error = lab("plan", "Store", *files, reject=code)
        if before == "Line(1, 50)":
            cause = "DivisionByZero" if "/" in after else "Contract"
            require("_Basket' (" + cause + ")" in error, error)
    for hidden, code in [
        ("const int Broken = AtOr(Pair(0, 1 / 0), 1, 0);", "GV2015"),
        ("int Hidden<T>(T x) { return x.Total; }", "LAB230"),
        ("const int Loop = Cycle(); int Cycle() { return Loop; }", "LAB300"),
        ("const T OpenConst<T> = 0;", "LAB100"),
    ]:
        app.write_text(SOURCE + "\nprivate " + hidden)
        lab("check", "Store", *files, reject=code)

    # Rebuild using the same paths. A change of spelling alone has no effect.
    app.write_text(SOURCE.replace("Totals<Line>", "Totals"))
    require(lab("plan", "Store", *files) == normal, "explicit vs inferred")
    app.write_text(SOURCE.replace("Line(3, 125)", "Line(4, 125)", 1))
    changed = folder / "changed.json"
    changed.write_bytes(lab("plan", "Store", *files))
    require(changed.read_bytes() != normal, "changed argument")
    serve("Store", changed, [("Price", [], 500), ("Quantity", [], 4), ("LazyPrice", [], 375)])
    app.write_text(SOURCE.replace("Totals<Line>(Open(Basket))", "Totals<Fee>(Pair(Fee(7), Fee(11)))"))
    retargeted = folder / "retargeted.json"
    retargeted.write_bytes(lab("plan", "Store", *files))
    serve("Store", retargeted, [("Price", [], 7), ("Quantity", [], 3), ("LazyPrice", [], 375)])
    app.write_text(SOURCE.replace("Line(3, 125)", "Line(4, 125)", 1))
    # The old package is a snapshot. Changed validators must be rechecked from source.
    pricing.write_text(PRICING.read_text().replace("Quantity >= 0", "Quantity < 4"))
    require("(Contract)" in lab("plan", "Store", *files, reject="GV2015"), "stale validator")
    app.write_text(SOURCE)
    pricing.write_text(PRICING.read_text())
    require(lab("plan", "Store", *files) == normal, "recovered source")
    docs = [dict(file=p.name, text=p.read_text()) for p in files]
    docs[2]["text"] = docs[2]["text"].replace("Line : Priced", "Line")
    reply = json.loads(run("dotnet", TOOL, "buffers", data=json.dumps(dict(documents=docs)).encode()))
    require(reply["diagnostic"]["code"] == "LAB210" and "entries" not in reply, reply)
    print("PASS open constraints, hidden declarations, nested validation, edits and unsaved input")


def visibility(folder):
    # A match needs a shared temporary. It must stay inside a build-only helper.
    app = folder / "Use.gvx"
    lib = folder / "Values.gvx"
    files = (app, lib, sample("Payments"))
    lib.write_text("""namespace Values;
import Payments;
public const int Amount = Option.Some(7) switch { Some(x) => x, None() => 1 / 0 };
""")
    app.write_text("""namespace Use;
import Values;
public int Get() { return Amount; }
public int Echo(int Amount) { return Amount; }
""")
    model = folder / "Use.json"
    model.write_bytes(lab("plan", "Use", *files))
    require(b"_initializer" not in model.read_bytes(), "switch helper retained")
    serve("Use", model, [("Get", [], 7), ("Echo", [19], 19)])
    lib.write_text(lib.read_text().replace("public const", "private const"))
    lab("plan", "Use", *files, reject="LAB223")


def main():
    for project in ("LanguageLab", "Library", "ModelLanguage/Tool", "RequestHost"):
        run("dotnet", "build", LAB.parent / project, "-c", "Release", "-v:q", "-m:2",
            "-nr:false", "-p:NuGetAudit=false")
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(dir=ROOT / "tmp") as root:
        folder = Path(root)
        mutations(folder, snapshot(folder))
        visibility(folder)


if __name__ == "__main__":
    main()
