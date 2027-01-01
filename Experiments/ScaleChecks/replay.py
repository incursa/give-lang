# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run from the checkout root after the four builds listed in Limits.md."""
import hashlib
import json
from pathlib import Path
import runpy
from tempfile import TemporaryDirectory

tools = runpy.run_path(str(Path(__file__).resolve().parents[1] / "LanguageBreadth/limits.py"))
ROOT, LIB, HOST, RUNNER, MODEL = (tools[k] for k in ("ROOT", "LIB", "HOST", "RUNNER", "MODEL"))
run, serve, request, compile_case = (tools[k] for k in ("run", "serve", "request", "compile_case"))
main_function, linear, repeated, fees, fields, chain, functions = (
    tools[k] for k in ("main_function", "linear", "repeated", "fees", "fields", "chain", "functions"))


def check(ok, details):
    if not ok:
        raise ValueError(details)


def execute(plan, n, expected):
    with TemporaryDirectory() as folder:
        path = Path(folder, "plan.json")
        path.write_bytes(plan)
        out, _ = run(RUNNER, path, "-", data=str(n).encode())
        check(json.loads(out) == str(expected), (n, expected, out))


def root(app, name, n, expected):
    message = request(str(n)).replace(b"Audit.main", name.encode())
    for mode in (False, True):
        row, = serve(app, [message], mode)
        check(row["value"] == str(expected) and row["failure"] is None, row)


def cases():
    live = repeated(6)
    dead = live.replace("return R6(n);", "return n;")
    for cmd in ("project-plan", "package"):
        base = compile_case("identity", main_function("return n;"), cmd)
        for label, source in (
            ("unused", dead),
            ("local", dead.replace("return n;", "var lost=R6(n);return n;")),
            ("object", dead.replace("return n;", "var lost=Box(R6(n));return n;") + "record Box{int x;}"),
            ("large", dead + "int Never(int n){" + linear(1300) + "return v1299;}"),
        ):
            check(compile_case(label, source, cmd) == base, label)
        check(compile_case("invalid", dead.replace("n * 2 + 1", "true"), cmd, "MS5109") is None, cmd)
        check(compile_case("cycle", dead + "int Loop(){return Loop();}", cmd, "MS5110") is None, cmd)
    retained = compile_case("used", live, "project-plan")
    package = json.loads(retained)["package"]
    check(len(package["bodies"]) == 8, "missing reusable bodies")
    for n in (-7, 0, 4, 11):
        execute(retained, n, (2*n+7)*64)
    execute(compile_case("fees", fees(43), "project-plan"), 4, 29)
    exported = compile_case("export", dead.replace("int R6(", "public int R6("), "package")
    root(exported, "Audit.main", 4, 4)
    root(exported, "Audit.R6", 4, 960)
    for mode in (False, True):
        rows = serve(exported, [request(str(n)).replace(b"Audit.main", b"Audit.R6")
                                for n in (-2147483648, 2147483647, 4)], mode)
        check([r["failure"] for r in rows] == ["Overflow", "Overflow", None] and rows[-1]["value"] == "960", rows)
    for count in (126, 127, 128, 1500):
        source = main_function(linear(count) + f"return v{count-1} + n;")
        execute(compile_case("linear", source, "project-plan"), 4, count + 8)
        app = compile_case("linear", source, "package")
        root(app, "Audit.main", 4, count + 8)


def write_source(folder, name, source):
    path = Path(folder, name + ".gv")
    path.write_text(source)
    path.with_suffix(".gv.json").write_text(json.dumps({"schema": "give.project.v3", "source": path.name}))
    return path


def boundaries():
    with TemporaryDirectory() as folder:
        lib = write_source(folder, "Lib", """namespace Lib;
private int Hidden(int x){return x+1;}
public int Seen(int x){return Hidden(x);}
public int Extra(int x){return x+2;}""")
        raw, _ = run(LIB, "pack", "Lib", lib)
        pin = hashlib.sha256(raw).hexdigest()
        module = Path(folder, "module.json")
        module.write_bytes(raw)
        main = write_source(folder, "App", """namespace App; import Lib;
public int main(int x){return Seen(x);}
public int Other(int x){return Extra(x);}""")
        common = ("--module", module, pin, main)
        app, _ = run(LIB, "package", "--entry", "App.main", *common)
        check([b["exports"][0]["name"] for b in json.loads(app)["bodies"]] ==
              ["App.main", "Lib.Hidden", "Lib.Seen"], "unexpected selected package")
        root(app, "App.main", 4, 5)
        for name in ("Lib.Hidden", "Lib.Seen", "App.Missing"):
            check(run(LIB, "package", "--entry", name, *common, allowed="inaccessible")[1], name)
        check(run(LIB, "package", "--module", module, "0"*64, main, allowed="SHA-256")[1], "wrong pin")
        main.write_text(main.read_text().replace("Seen(x)", "Hidden(x)"))
        check(run(LIB, "package", *common, allowed="MS5106")[1], "private import")
        check(compile_case("signature", "namespace P; private record Box{int x;} "
                           "public Box Bad(int x){return Box(x);} public int main(){return 0;}",
                           "package", "GV4011") is None, "private signature")

        data = compile_case("retained", repeated(6), "project-plan")
        path = Path(folder, "model.json")
        path.write_bytes(data)
        check(run(LIB, "explain-plan", path, allowed="Retained transforms")[1], "unsupported target")
        for label, error in (("version", "Unsupported transform"), ("body", "dependency"),
                             ("authority", "pure transform")):
            doc = json.loads(data)
            if label == "version":
                doc["schema"] = "give.transform.v3"
            elif label == "body":
                body = doc["package"]["bodies"][0]["exports"][0]["plan"]
                body["result"] = 1
                body["steps"][-1]["activity"]["inputs"] = [123456]
            else:
                app = compile_case("read", "namespace Audit; read int Get(); public int main(){return Get();}",
                                   "package")
                doc["package"] = json.loads(app)
            path.write_text(json.dumps(doc))
            check(run(RUNNER, path, "-", data=b"4", allowed=error)[1], label)
        # Pre-liveness source archive and changed transform bundle both rebuild.
        preview = runpy.run_path(str(ROOT / "Experiments/DeveloperPreview/tools.py"))
        for source, schema in ((main_function("var x=n+1;return n;"), "give.bundle.v1"),
                               (repeated(6), "give.bundle.v6")):
            path = write_source(folder, "Check", source)
            value = "4" if schema.endswith("v1") else "960"
            path.with_suffix(".gv.tests.json").write_text(json.dumps(dict(schema="give.tests.v1",
                cases=[dict(input="4", value=value)])))
            archive = Path(folder, schema + ".zip")
            if schema.endswith("v1"):
                old, _ = run(LIB, "project-plan", "--rebuild-original", "--legacy-text", path)
                check(len(json.loads(old)["body"]["exports"][0]["plan"]["steps"]) == 3, "original slots")
                archive.write_bytes(preview["bundle"](path.name, preview["project"](path), old, schema))
            else:
                preview["main"]("bundle", path, archive)
            preview["main"]("verify", archive)
    print("PASS selected roots, pins, inaccessible names and signatures, model validation, bundle rebuilds")


if __name__ == "__main__":
    cases()
    boundaries()
