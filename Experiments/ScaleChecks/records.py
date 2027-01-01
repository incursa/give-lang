# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise wide input, nominal boundaries and deep projections, without timings."""
import json
import subprocess
from replay import ROOT, LIB, RUNNER, Path, TemporaryDirectory, check, compile_case, fields, linear, run


def verify(source, data, expected, projections=None, bad=None):
    plan = compile_case("record", source, "project-plan")
    doc = json.loads(plan)
    steps = doc["body"]["exports"][0]["plan"]["steps"]
    if projections is not None:
        check(len(steps) == projections, steps)
    with TemporaryDirectory() as folder:
        path = Path(folder, "input.json")
        path.write_bytes(plan)
        encoded = json.dumps(data).encode()
        output, _ = run(RUNNER, path, "-", data=encoded)
        check(json.loads(output) == expected, output)
        if bad:
            check(run(RUNNER, path, "-", data=json.dumps(bad).encode(), allowed="record")[1], "invalid input")
        if doc["schema"] == "give.scalar.wide.v1":
            if len(data["fields"]) > 64:
                check(run(LIB, "explain-plan", path, allowed="64 input leaves")[1], "numeric host arity")
            if isinstance(expected, str):
                subprocess.run(["node", "-e", """
                    require('./Experiments/PipelineJS/scalar.js');
                    const fs = require('node:fs');
                    const v = JSON.parse(fs.readFileSync(0,'utf8'), (k,v) => typeof v === 'string' && /^\\d+$/.test(v) ? BigInt(v) : v);
                    for (const proof of [true,false])
                        if (GiveScalar.read(fs.readFileSync(process.argv[1]),{proof})(v)!==BigInt(process.argv[2])) process.exit(1);
                """, path, expected], cwd=ROOT, input=encoded, check=True, timeout=10)
            doc["schema"] = "give.scalar.v6"
            path.write_text(json.dumps(doc))
            check(run(RUNNER, path, "-", data=encoded, allowed="version")[1], "downgraded layout")


if __name__ == "__main__":
    for n in (64, 65, 128, 256, 257, 1024, 8192):
        declaration = "namespace W; public record R{" + "".join(f"int f{i};" for i in range(n)) + "}"
        code = declaration + f"public int main(R a){{return a.f{n-1};}}"
        data = dict(type="R", fields={f"f{i}": str(i) for i in range(n)})
        bad = dict(type="R", fields=dict(data["fields"], f0=None))
        verify(code, data, str(n-1), 2, bad)
        if n == 65:
            verify(declaration + "public R main(R a){return a;}", data, data, 67)
            verify(declaration + "public int main(R a){var n=a.f0;" + linear(96) + "return v95;}", data, "96", 194)
    for n in (16, 17, 32, 33):
        types = "".join(f"public record R{i}{{" + ("int" if i == 0 else f"R{i-1}") + " x;}" for i in range(n))
        code = "namespace W;" + types + f"public int main(R{n-1} a){{return a" + ".x"*n + ";}"
        if n > 32:
            check(compile_case("too deep", code, "project-plan", "GV2004") is None, n)
            continue
        data = "42"
        for i in range(n):
            data = dict(type=f"R{i}", fields={"x":data})
        verify(code, data, "42", 2)
    data = dict(type="Data", fields={f"b{i}":dict(type="Block", fields={f"v{j}":str(j) for j in range(8)})
                                    for i in range(8)})
    data["fields"]["version"] = "15"
    verify(fields(65), data, "0", 2)

    # Reaching 32 levels adds 64 containers. The last leaf is itself an
    # array, even for the identity return and a result that ignores it.
    code = "namespace W;" + "".join(
        f"public record R{i}{{" + ("lines" if i == 0 else f"R{i-1}") + " x;}" for i in range(32))
    data = ["first", "last"]
    for i in range(32):
        data = dict(type=f"R{i}", fields={"x": data})
    verify(code + "public R31 main(R31 a){return a;}", data, data, 3)
    verify(code + "public int main(R31 a){return 42;}", data, "42", 2)

    # Avoid spending plan slots traversing child types with no validators.
    head = "namespace W; public record Leaf{int n;} public record Row{"
    code = head + "".join(f"Leaf f{i};" for i in range(256)) + "} public int main(Row a){return a.f255.n;}"
    data = dict(type="Row", fields={f"f{i}": dict(type="Leaf", fields={"n": str(i)}) for i in range(256)})
    verify(code, data, "255", 2)
    checked = code.replace("int n;", "int n; requires Valid;") + "bool Valid(int n){return n>=0;}"
    with TemporaryDirectory() as folder:
        path = Path(folder, "validated.json")
        path.write_bytes(compile_case("256 mandatory checks", checked, "project-plan"))
        check(json.loads(run(RUNNER, path, "-", data=json.dumps(data).encode())[0]) == "255", "last projection")
        data["fields"]["f0"]["fields"]["n"] = "-1"
        result, _ = run(RUNNER, "--transform-outcome", path, "-", data=json.dumps(data).encode())
        check(json.loads(result)["failure"] == "Contract", "unused child validation was dropped")
    print("PASS wide and deep snapshots, child records, deepest array and mandatory validation")

    wide = ("namespace Cells; bool Valid(int n){return n>=0;} public record Checked{int n;requires Valid;} "
            "public record Row{" + "".join(f"int f{i};" for i in range(64)) +
            "Checked last;} public int main(Row row){var amount=row.f0; var sum=0;"
            "for(var i=0;i<2;i++){sum=sum+amount;} return sum;}")
    with TemporaryDirectory() as folder:
        path = Path(folder, "Cells.json")
        path.write_bytes(compile_case("loop and validator", wide, "project-plan"))
        subprocess.run(["node", ROOT / "Experiments/ScaleChecks/records.cjs", path],
                       cwd=ROOT, check=True, timeout=10)
