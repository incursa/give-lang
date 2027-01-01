# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check source-bearing versions, ABI stability and independent reader replay for local annotations."""
import json
import sys
from pathlib import Path
from tempfile import TemporaryDirectory

from arrays import bundle, compile_give, pin
from indexing import LIBRARY, PREVIEW, check, run, source
from primitives import call, rejected

SCHEMA = b"give.module.v20"


def bundles(folder):
    code = "public int main(int n){int result=n+3;return result;}"
    original = source(folder, "Older", "namespace App;" + code.replace("int result", "var result"))
    expected = compile_give("project-plan", original)
    compile_give("project-bundle-schema", "--typed-local-source", original, reject="give.bundle.v26")
    for name, body in [
        ("Plain", code),
        ("Dormant", "private int F(int n){int a=n;return a;}" + code.replace("int result", "var result")),
        ("Mixed", "public theorem Keep(int n) proves n+0==n {rewrite forward;}" + code),
        ("Updated", "private void Inc(mut int x){int amount=3;x=x+amount;}"
         "public int main(int n){var a=n;Inc(mut a);return a;}"),
        ("Stored", "public int main(int n){int[] a=Append(int[](),n);return a[0]+3;}"),
        ("Loop", "private record R{int qty;} public int main(int n){R x=R(n);"
         "for(var i=0;i<3;i++){x=R(x.qty+1);}return x.qty;}"),
    ]:
        app = source(folder, name, "namespace App;" + body, [{"input": str(k), "value": str(k+3)} for k in (-5, 0, 7)])
        check(compile_give("project-bundle-schema", "--typed-local-source", app).strip() == b"give.bundle.v26", name)
        data = compile_give("project-plan", app)
        if name in ("Plain", "Dormant", "Mixed"):
            check(data == expected, "local declaration changed executable bytes")
        _, plan = bundle(folder, app, 26)
        check(json.loads(data) == plan, "bundle replay")
        for mode in ("--legacy-text", "--rebuild-original"):
            rejected("dotnet", LIBRARY, "project-plan", mode, app)
        rejected(sys.executable, PREVIEW, "bundle", "--legacy-text", app, folder / "rejected.zip")
        check(not (folder / "rejected.zip").exists(), "legacy writer published an unsupported program")
    print("PASS typed locals in six source bundles, unchanged scalar and mixed profiles, relabel refusal")


def modules(folder):
    route = "namespace App;import Shop;public int main(int n){return "
    plain = source(folder, "PlainApp", route + "Cost(n);}")
    for name, api, expr in [
        ("Terms", ["public int Cost(int n){int part=n+2;return part;}"], "Cost(n)"),
        ("Fields", ["private record Ticket{int qty;} private Ticket Create(int n){return Ticket(n);}",
                    "public int Cost(int n){Ticket part=Create(n);return part.qty+2;}"], "Cost(n)"),
        ("Frozen", ["private const int Added=Units();private int Units(){int extra=2;return extra;}"
                    "public int Cost(int n){return Added+n;}"], "Cost(n)"),
        ("Changed", ["public int Cost(int n){int piece=n;Inc(mut piece);return piece;}"
                     "private void Inc(mut int x){int extra=2;x=x+extra;}"], "Cost(n)"),
        ("Rule", ["public theorem Keep(int x) proves x+0==x {rewrite forward;}"
                  "public int Cost(int n){int piece=n;return piece+2;}"], "Cost(n)"),
        ("Slots", ["public int Cost(int n){int[] xs=Append(int[](),n+2);return xs[0];}"], "Cost(n)"),
        ("Pair", ["public Y Pick<X,Y>(X a,Y b){Y second=b;return second;}"], "Pick<bool,int>(true,n+2)"),
    ]:
        files = [source(folder, name+str(i), "namespace Shop;" + code) for i, code in enumerate(api)]
        app = source(folder, name+"App", route + expr + ";}")
        data = compile_give("pack", "Shop", *files)
        check(json.loads(data)["schema"] == SCHEMA.decode(), name)
        check(compile_give("pack", "Shop", *reversed(files)) == data, "unstable pin")
        module = folder / (name+".module")
        module.write_bytes(data)
        digest = pin(data)
        package = compile_give("package", "--module", module, digest, app)
        check(package == compile_give("package", "--entry", "App.main", app, *files), name)
        program = folder / (name+".json")
        program.write_bytes(package)
        call(program, [("App.main", [str(n)], str(n+2), None) for n in (-8, 0, 4)])
        compile_give("package", "--module", module, "0"*64, app, reject="pin")
        compile_give("package", "--legacy-text", "--module", module, digest, app, reject="GV2120")
        compile_give("project-check", "--legacy-text", "--pack", "Shop", *files,
                     reject="GV2114" if name=="Rule" else "GV2120")
        for wrong in (data+b" ", data.replace(SCHEMA, b"give.module.v19"), data.replace(SCHEMA, b"give.module.v4")):
            module.write_bytes(wrong)
            rejected("dotnet", LIBRARY, "package", "--module", module, pin(wrong), app)
        print("PASS", name, digest)
    # The type annotation must be bound before an initializer runs, even
    # for a caller which cannot see the helper or its source.
    unit = source(folder, "Bad", "namespace Shop;private const int A=J();"
                  "private int J(){int a=1/0;return a;}public int Cost(int n){return n;}")
    compile_give("pack", "Shop", unit, reject="GV2015")
    old = source(folder, "Good", "namespace Shop;public int Cost(int n){var x=n;return x;}")
    data = compile_give("pack", "Shop", old)
    check(json.loads(data)["schema"] == "give.module.v4", "old schema changed")
    for wrong in (data.replace(b"give.module.v4", SCHEMA), data.replace(b"var x=n", b"int x=n")):
        module.write_bytes(wrong)
        compile_give("package", "--module", module, pin(wrong), plain, reject="GV2120")

    flat = source(folder, "Flat", "int Cost(int n){long part=n;return (int)part;}")
    consumer = source(folder, "Consumer", "int main(int n){int x=Cost(n);return x;}")
    data = compile_give("pack", "Flat", flat)
    check(json.loads(data)["schema"] == SCHEMA.decode(), "flat module")
    module.write_bytes(data)
    program.write_bytes(compile_give("link", module, pin(data), consumer))
    call(program, [("App.main", [str(n)], str(n), None) for n in (-1, 4)], scalar=True)
    print("PASS flat typed library and consumer, authenticated annotation, no legacy upgrade")


if __name__ == "__main__":
    with TemporaryDirectory() as temp:
        modules(Path(temp))
        bundles(Path(temp))
