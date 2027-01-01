# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Measure source, plan and boundary limits without timing or touching the examples.

Run after building the four projects in Limits.md. Print JSON lines to stdout.
A formerly rejected program that now works is useful evidence, not a test failure.
"""
import base64
import json
from pathlib import Path
import runpy
import subprocess
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[2]


def tool(project, name):
    return ROOT / "Experiments" / project / "bin/Release/net10.0" / (name + ".dll")


LIB = tool("Library", "Monad.Library")
HOST = tool("RequestHost", "RequestHost")
RUNNER = tool("RecordRunner", "RecordRunner")
MODEL = tool("ModelLanguage/Tool", "ModelTool")


def run(exe, *args, data=b"", allowed=None):
    p = subprocess.run(["dotnet", exe, *args], input=data, capture_output=True, timeout=120)
    if p.returncode == 0:
        return p.stdout, None
    error = p.stderr.decode().strip()
    if p.returncode != 1 or p.stdout or not allowed or allowed not in error:
        raise RuntimeError(f"{exe.name} {args[0]} exited {p.returncode}: {error[:500]}")
    return None, error.splitlines()[0]


def report(case, command, **facts):
    print(json.dumps(dict(case=case, command=command, **facts)), flush=True)


def compile_case(case, source, command, allowed=None):
    units = [source] if isinstance(source, str) else source
    with TemporaryDirectory() as work:
        files = []
        for i, text in enumerate(units):
            path = Path(work, f"Case{i}.gv")
            path.write_bytes(text.encode())
            path.with_suffix(".gv.json").write_text(json.dumps(
                {"schema": "give.project.v3", "source": path.name}), encoding="utf-8")
            files.append(path)
        prefix = ["Audit"] if command == "pack" else []
        out, error = run(LIB, command, *prefix, *files, allowed=allowed)
        if error:
            for directory in (Path(work), Path(work).resolve()):
                error = error.replace(str(directory / "Case0.gv"), "Case0.gv")
    facts = dict(units=len(files), sourceBytes=sum(len(s.encode()) for s in units))
    if error:
        report(case, command, **facts, rejected=error)
        return None
    if command not in ("pack", "project-check"):
        doc = json.loads(out)
        if doc.get("schema") in ("give.transform.v1", "give.transform.v2"):
            doc = doc["package"]
        bodies = doc["bodies"] if "bodies" in doc else [doc["body"]]
        sizes = [len(e["plan"]["steps"]) for b in bodies for e in b["exports"]]
        facts.update(bodies=len(sizes), slots=sum(sizes), largest=max(sizes))
    report(case, command, **facts, outputBytes=len(out))
    return out


def main_function(body):
    return "namespace Audit;\npublic int main(int n) { " + body + " }\n"


def linear(count):
    return "".join(f"var v{i} = " + ("n" if not i else f"v{i-1}") + " + 1;\n"
                   for i in range(count))


def repeated(depth):
    return (main_function(f"return R{depth}(n);") + "int R0(int n) { return n * 2 + 1; }\n" +
            "".join(f"int R{i}(int n) {{ return R{i-1}(n) + R{i-1}(n+1); }}\n"
                    for i in range(1, depth + 1)))


def fees(count):
    steps = "".join(f"var v{i} = " + ("n" if not i else f"v{i-1}") + f" + Fee(n,{i});\n"
                    for i in range(count))
    return (main_function(steps + f"return v{count-1};") +
            "int Fee(int count, int floor) { return if (count < floor) { 0 } else { 5 }; }")


def fields(count):
    return ("namespace Audit;\npublic record Block { " + "".join(f"int v{i};" for i in range(8)) +
            " }\npublic record Data { " + "".join(f"Block b{i};" for i in range(8)) +
            ("int version;" if count == 65 else "") +
            " }\npublic int main(Data a) { return a.b0.v0; }\n")


def chain(edges):
    return main_function("return F1(n);") + "".join(
        f"int F{i}(int x) {{ return " + ("x" if i == edges else f"F{i+1}(x)") + "; }\n"
        for i in range(1, edges + 1))


def functions(count):
    return "namespace Audit;\n" + "".join(f"public int H{i}(int x) {{ return x; }}\n"
                                           for i in range(count))


def serve(package, requests, checked=False):
    with TemporaryDirectory() as work:
        path = Path(work, "package.json")
        path.write_bytes(package)
        flags = ["--checked"] if checked else []
        data, _ = run(HOST, "--serve", path, *flags, data=b"\n".join(requests) + b"\n")
        replies = [json.loads(line) for line in data.splitlines()]
        if len(replies) != len(requests):
            raise ValueError("Missing replies")
        return replies


def request(value):
    return json.dumps({"id": "1", "entry": "Audit.main", "args": [value]},
                      separators=(",", ":")).encode()


def programs():
    for depth in (5, 6):
        source = repeated(depth)
        compile_case(f"paired-{depth}", source, "project-plan")
        app = compile_case(f"paired-{depth}", source, "package")
        # Every level doubles the paths. In aggregate each path adds depth/2 to n.
        for checked in (False, True):
            items = (-7, 0, 4, 11)
            rows = serve(app, [request(str(n)) for n in items], checked)
            for n, row in zip(items, rows):
                if row["failure"] or row["value"] != str((2*n+1+depth) * 2**depth):
                    raise ValueError((depth, n, row))
    unused = repeated(6).replace("return R6(n);", "return n;")
    compile_case("unused", unused, "project-plan")
    compile_case("unused", unused, "package")
    for n in (42, 43):
        compile_case(f"fees-{n}", fees(n), "project-plan")
        compile_case(f"fees-{n}", fees(n), "package")
    for n in (255, 256, 257):
        code = main_function(linear(127) + {255: "return v126;", 256: "return v126 + n;", 257: "return v126 + 1;"}[n])
        compile_case(f"body-{n}", code, "project-plan")
        compile_case(f"body-{n}", code, "package")
    for n in (63, 64, 128, 129):
        compile_case(f"edges-{n}", chain(n), "project-plan")
        compile_case(f"edges-{n}", chain(n), "package")
    for n in (64, 65):
        compile_case(f"operators-{n}", main_function("return n" + " + 1"*n + ";"),
                     "project-plan", "MS2010" if n > 64 else None)
        compile_case(f"leaves-{n}", fields(n), "project-plan")
        # A scalar entry permits testing the record helper without exporting a record port.
        compile_case(f"leaves-{n}", fields(n) + "public int Start(int x){return x;}",
                     "package")
        compile_case(f"exports-{n}", functions(n), "pack", "public declarations" if n > 64 else None)
        units = [f"namespace Unit{i}; public int Run(int x){{return x;}}" for i in range(n)]
        compile_case(f"files-{n}", units, "package")
    for count in (95, 96):
        source = ("namespace Audit;\npublic record Data { " + "".join(f"int x{i};" for i in range(64)) +
                  " }\npublic int main(Data a) { var n=a.x0;\n" + linear(count) + f"return v{count-1}; }}")
        compile_case(f"input-work-{count}", source, "project-check")
        compile_case(f"input-work-{count}", source, "project-plan")
    for n in (16, 17):
        types = "".join(f"public record T{i} {{ " + ("int" if i == n else f"T{i+1}") +
                        " x; }\n" for i in range(1, n + 1))
        code = "namespace Audit;\n" + types + "public int main(T1 a){return a" + ".x"*n + ";}"
        compile_case(f"depth-{n}", code, "project-plan")
        code = main_function("return " + "if(n==1){"*n + "2" + "}else{0}"*n + ";")
        compile_case(f"choices-{n}", code, "project-plan", "MS2012" if n > 16 else None)
    for n in (32, 33):
        code = main_function("return " + " + ".join(["Fee(n)"]*n) + ";") + "int Fee(int x){return x;}"
        compile_case(f"terms-{n}", code, "project-plan", "MS2010" if n == 33 else None)
        args = ",".join(f"int a{i}" for i in range(n))
        code = main_function("return F(" + ",".join(["n"]*n) + ");") + f"int F({args}){{return a0;}}"
        compile_case(f"parameters-{n}", code, "project-plan", "MS5201" if n > 32 else None)
    for n in (1024, 1025):
        compile_case(f"declarations-{n}", functions(n), "package", None)
        aliases = "".join(f"var a{i}=n;\n" for i in range(n-2))
        compile_case(f"bindings-{n}", main_function(aliases + "return n;"),
                     "project-plan")


def conversions():
    # All methods are at or below the individual 256-activity limit.
    src = "namespace Audit;\n" + "".join(
        f"public int Part{i}(int n){{\n" + linear(127) + "return v126+n;}\n" for i in range(16))
    for extra in (0, 1):
        case = f"conversion-{4096+extra}"
        app = compile_case(case, src + "public int Extra(int n){return n;}"*extra, "package")
        with TemporaryDirectory() as work:
            folder = Path(work)
            original = folder / "original.json"
            original.write_bytes(app)
            for ext in ("gmb", "gasm"):
                target = folder / ("copy." + ext)
                run(MODEL, "numeric", original, target)
                restored = folder / (ext + ".json")
                run(MODEL, "numeric", target, restored)
                if restored.read_bytes() != app:
                    raise ValueError("Round trip changed package")
                report(case, ext, outputBytes=target.stat().st_size)


def inputs():
    source = "namespace Audit; public int main(bytes b){return ByteCount(b);}"
    app = compile_case("input", source, "package")
    sizes = [786399, 786400, 800000, 2]
    messages = [request(base64.b64encode(bytes(size)).decode()) for size in sizes]
    for size, line, reply in zip(sizes, messages, serve(app, messages)):
        accepted = reply["value"] == str(size) and reply["failure"] is None
        refused = (size in (786400, 800000) and reply["failure"] == "InvalidRequest"
                   and reply["value"] is None and not reply["calls"])
        if not accepted and not refused:
            raise ValueError(reply)
        report("input", "serve", rawBytes=size, frameBytes=len(line), failure=reply["failure"])
    with TemporaryDirectory() as work:
        plan = Path(work, "size.json")
        plan.write_bytes(compile_case("input", source, "project-plan"))
        for size in (800000, 1048576, 1048577):
            result, error = run(RUNNER, plan, "-", data=bytes(size),
                                allowed="Scalar input exceeds" if size > 1048576 else None)
            if not error and json.loads(result) != str(size):
                raise ValueError(result)
            report("input", "run-plan", rawBytes=size, failure=error)


def tariffs():
    generator = runpy.run_path(str(ROOT / "Benchmarks/Preview/Project/generate.py"))
    for regions, extra, reason in [(25, 0, None), (31, 0, None), (32, 0, None),
                                   (31, 1, None), (31, 2, None)]:
        units = []
        for i in range(regions):
            tariff = "\n".join(generator["schedule"](i)) + "\n"
            if tariff.count("    return fee00") != generator["BANDS"]:
                raise ValueError("Tariff generator changed")
            additions = "".join(f" + if (sheets < {9900+j}) {{ 0 }} else {{ 2 }}" for j in range(extra))
            units.append(tariff.replace("    return fee00", "    return fee00" + additions))
            units.append("\n".join(generator["entries"](i)) + "\n")
        compile_case(f"tariff-{regions}-extra-{extra}", units, "package", reason)


if __name__ == "__main__":
    programs()
    conversions()
    inputs()
    tariffs()
