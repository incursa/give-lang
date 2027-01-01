# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run from the repository root after building Library and RecordRunner."""
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from arrays import bundle, compile_give
from indexing import PREVIEW, check, run, source
from primitives import rejected, RUNNER

sys.path.insert(0, str(PREVIEW.parent))
import tools


def row(name, **fields):
    return {"type": name, "fields": fields}


def reissue(folder, app, schema, *, replace_plan=None):
    # Recompute all hashes so a wrong version fails at its semantic check.
    with ZipFile(folder / (app.name + ".zip")) as archive:
        files = {name: archive.read(name) for name in archive.namelist()
                 if name not in ("plan.json", "bundle.json")}
        plan = archive.read("plan.json") if replace_plan is None else replace_plan
    other = folder / "forged.zip"
    other.write_bytes(tools.bundle(app.name, files, plan, schema))
    run(sys.executable, PREVIEW, "verify", other, reject="give verify failed")


def exercise(folder):
    chain = "".join(f"var v{i}={'n' if i == 0 else 'v' + str(i-1)}+1;" for i in range(150))
    grow = "int Grow(int n){" + chain + "return v149;}"
    records = """bool Positive(int n){return n>0;}
record Query{int n;requires Positive;}
record Reply{int value;int inverse;}
"""
    def query(n):
        return json.dumps(row("Query", n=str(n)))
    cases = [{"input": query(2), "value": row("Reply", value="152", inverse="4")},
             {"input": query(0), "failure": "Contract"},
             {"input": query(2147483647), "failure": "Overflow"}]
    for comma in ("", ",\n"):
        label = "Marked" if comma else "Plain"
        body = "Reply main(Query q){return Reply(Grow(q.n),8/q.n" + comma + ");}"
        app = source(folder, label, records + grow + body, cases)
        plan = compile_give("project-plan", app)
        pin, model = bundle(folder, app, 29)
        check(model == json.loads(plan) and model["schema"] == "give.transform.v2", label)
        check(model["recordInput"] == "record.Query.n.int", model["recordInput"])
        if not comma:
            original = plan
        else:
            check(plan == original, "a trailing comma changed the retained plan")
        other = folder / (label + ".again.zip")
        run(sys.executable, PREVIEW, "bundle", app, other)
        check(other.read_bytes() == (folder / (app.name + ".zip")).read_bytes(), pin)
        reissue(folder, app, "give.bundle.v28")
        reissue(folder, app, "give.bundle.v29", replace_plan=plan + b" ")
        analysis = json.loads(compile_give("project-inspect", app))
        check(analysis["version"] == model["schema"] and analysis["inputs"] == [model["recordInput"]]
              and analysis["requiredArguments"] == [0] and analysis["recordResult"]
              and not analysis["requirements"] and not analysis["hostCalls"], analysis)
        static = run(sys.executable, PREVIEW, "inspect", app)
        check(b"give.transform.v2 static" in static and b"Retained dependencies" in static, static)
        rejected(sys.executable, PREVIEW, "inspect", app, query(2))
        for mode in ("--rebuild-original", "--legacy-text"):
            rejected(sys.executable, PREVIEW, "bundle", mode, app, folder / "old.zip")
            check(not (folder / "old.zip").exists(), "published invalid archive")
        saved = folder / "model.json"
        saved.write_bytes(plan)
        # A framing fault cannot satisfy an expected execution failure.
        malformed = folder / "invalid.json"
        malformed.write_bytes(b"{}")
        rejected("dotnet", RUNNER, "--transform-outcome", saved, malformed)

    # Only the retained boundary requires the new version.
    scalar = source(folder, "Small", records + "Reply main(Query q){return Reply(q.n+150,8/q.n);}", cases)
    small = json.loads(compile_give("project-plan", scalar))["schema"]
    check(small.startswith("give.scalar."), small)
    old = source(folder, "Ordinary", grow + "int main(int n){return Grow(n);}",
                 [{"input": "2", "value": "152"}])
    for app in (scalar, old):
        out = folder / (app.name + ".zip")
        run(sys.executable, PREVIEW, "bundle", app, out)
        run(sys.executable, PREVIEW, "verify", out)
        with ZipFile(out) as archive:
            check(json.loads(archive.read("bundle.json"))["schema"] != "give.bundle.v29", app)
            if app == old:
                check(json.loads(archive.read("plan.json"))["schema"] == "give.transform.v1", app)
        reissue(folder, app, "give.bundle.v29")

    # A rejected record must fail even if main never reads a field.
    unused = source(folder, "Ignored", records + grow + "int main(Query q){return Grow(1);}",
                    [{"input": query(2), "value": "151"}, {"input": query(-1), "failure": "Contract"}])
    output = source(folder, "Output", records + grow + "Reply main(int n){return Reply(Grow(n),8/n);}",
                    [{"input": "2", "value": row("Reply", value="152", inverse="4")},
                     {"input": "0", "failure": "DivisionByZero"}])
    for app in (unused, output):
        model = json.loads(compile_give("project-plan", app))
        check(model["schema"] == "give.transform.v2" and (model["recordInput"] is None) == (app == output), app)
        run(sys.executable, PREVIEW, "test", app)


if __name__ == "__main__":
    with TemporaryDirectory() as temp:
        exercise(Path(temp))
    print("PASS record transforms, flat and marked source, exact v29 rebuild, rejected relabels, v1 and scalar controls")
