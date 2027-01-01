# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check source-bearing versions and independent legacy foreach replay."""
from importlib.util import module_from_spec, spec_from_file_location
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory

from arrays import bundle, compile_give, pin
from indexing import LIBRARY, PREVIEW, check, run, source
from primitives import rejected


def original_bundle(folder):
    # Rebuild the signed b100aeb fixture with the Give computation schema.
    # The old parser erased "int" in foreach and inferred char for a text source.
    code = "namespace Count; public int main(string s){var n=0;foreach(int c in s){n=n+1;}return n;}\n"
    original = {
        "Count.gv": code.encode(),
        "Count.gv.json": b'{"schema":"give.project.v3","source":"Count.gv"}\n',
        "Count.gv.tests.json": '{"schema":"give.tests.v1","cases":[{"input":"🎸","value":"1"}]}\n'.encode(),
    }
    file = source(folder, "Count", code.replace("int c in", "var c in"))
    plan = compile_give("project-plan", file)
    tools = spec_from_file_location("tools", PREVIEW)
    helper = module_from_spec(tools)
    tools.loader.exec_module(helper)
    archive = helper.bundle(file.name, original, plan, "give.bundle.v15")
    digest = "2b93bbc256c992d593af9997e8113272002c4680162c98fa52f2dc2f196a3ba7"
    check(pin(archive) == digest, "historical writer bytes changed")
    path = folder / "Count.zip"
    path.write_bytes(archive)
    run(sys.executable, PREVIEW, "verify", path)
    check(pin(path.read_bytes()) == digest, "verification changed the historical bundle")
    file.write_text(code, encoding="utf-8")
    compile_give("project-plan", file, reject="GV2034")
    # The compatibility conversion must never apply to a new source archive.
    path.write_bytes(helper.bundle(file.name, original, plan, "give.bundle.v27"))
    run(sys.executable, PREVIEW, "verify", path, reject="give verify failed")
    check(file.read_text(encoding="utf-8") == code, "source changed on verification")
    print("PASS original give.bundle.v15 with inferred text iteration, strict new-source diagnosis")


def original_array_bundle(folder):
    # Original v21 stored just the columns. Counting the rows then demanded
    # column zero, even when the program never used that field.
    code = 'namespace Archive;private record Row{int hidden;int key;}public int main(int n){var rows=Append(Row[](),Row(10/n,7));return Count(rows);}'
    app = source(folder, "Archive", code,
                 [{"input": "0", "failure": "DivisionByZero"}, {"input": "1", "value": "1"}])
    spec = spec_from_file_location("tools", PREVIEW)
    tools = module_from_spec(spec)
    spec.loader.exec_module(tools)
    schema = "give.bundle.v21"
    old = compile_give("project-plan", "--rebuild-pinned", schema, app)
    original = tools.project(app)
    archive = tools.bundle(app.name, original, old, schema)
    # Pin the b100aeb fixture rebuilt with the Give computation schema.
    digest = "75ff46db5d0fae9643e0611acc8bf2de0483ace94d9ccc009afae8f5243e0b45"
    check(pin(archive) == digest, "historical array bundle changed")
    path = folder / "Archive.original.zip"
    path.write_bytes(archive)
    run(sys.executable, PREVIEW, "verify", path)
    check(pin(path.read_bytes()) == digest, "verification changed the old array bundle")
    for version in (20, 27):
        rejected("dotnet", LIBRARY, "project-plan", "--rebuild-pinned", f"give.bundle.v{version}", app)
    fresh = source(folder, "Archive", code,
                   [{"input": "0", "value": "1"}, {"input": "1", "value": "1"}])
    _, plan = bundle(folder, fresh, 27)
    check(plan["schema"] == "give.scalar.v19", plan["schema"])
    check(plan == json.loads(compile_give("project-plan", fresh)), "fresh plan differs from rebuilt source")
    path.write_bytes(tools.bundle(app.name, original, old, "give.bundle.v27"))
    run(sys.executable, PREVIEW, "verify", path, reject="give verify failed")
    print("PASS original column demand and new independent row lengths on identical source")


def current(folder):
    for name, decl, result, scalar in [
        ("Message", 'public text main(int n){return "id=" + n;}', "id=5", None),
        ("Guard", 'private T Pick<T>(T a,int n,T b){if(n>0){return a;}return b;} public int main(int n){return Pick<int>(n,n,1);}', "5", None),
        ("DormantGuard", 'private T Pick<T>(T a,int n,T b){if(n>0){return a;}return b;} public int main(int n){return n;}', "5", None),
        ("Returns", 'public int main(int n){if(n<0)return 0;else return n;}', "5", None),
        ("Advance", 'public int main(int n){int i=n;i++;i*=2+3;return i;}', "30", None),
        ("Header", 'public int main(int n){var k=n;foreach(char c in "x🎸"){k=k+1;}return k;}', "7", None),
        ("Slice", 'public text main(int n){return "x🎸abcd"[1..n];}', "🎸abc", "give.scalar.v18"),
        ("Folded", 'private const string Part="x🎸a"[1..^1]; public text main(int n){return Part;}', "🎸", None),
        ("GuardRow", 'private record Row{int x;int y;}public int main(int n){return Require(n>0,Row(n,1/0)).x;}', "5", None),
        ("DormantRow", 'private record R{int x;}private int Pick(int n){return Require(n>0,R(n)).x;}public int main(int n){return n;}', "5", None),
        ("Each", 'public int main(int n){var k=0;foreach(var x in Append(int[](),n)){k=k+x;}return k;}', "5", None),
        ("EachDormant", 'private int Last(int[] a){var k=0;foreach(int x in a){k=x;}return k;}public int main(int n){return n;}', "5", None),
        ("Unused", 'private string Tail(string s){return s[1..];} public int main(int n){return n;}', "5", None),
    ]:
        app = source(folder, name, "namespace App;" + decl, [{"input": "5", "value": result}])
        schema = compile_give("project-bundle-schema", "--expression-source", app).strip()
        check(schema == b"give.bundle.v27", name)
        plan = json.loads(compile_give("project-plan", app))
        if scalar:
            check(plan["schema"] == scalar, (name, plan["schema"]))
        else:
            check(plan["schema"] != "give.scalar.v18", "source syntax alone raised the executable profile")
        _, sealed = bundle(folder, app, 27)
        check(plan == sealed, "source and bundled models differ")
        for mode in ("--legacy-text", "--rebuild-original"):
            rejected("dotnet", LIBRARY, "project-plan", mode, app)
        target = folder / (name + ".legacy.zip")
        rejected(sys.executable, PREVIEW, "bundle", "--legacy-text", app, target)
        check(not target.exists(), "legacy writer published new source")
    print("PASS extended source bundles, exact executable version, downgrade and replay refusals")


def modules(folder):
    app = source(folder, "Buyer", "namespace Buyer;import Catalog;public string main(int n){return Label(n);}")
    for name, code in [
        ("Guard", 'private T Pick<T>(T a,int n,T b){if(n>0){return a;}return b;} public string Label(int n){return FormatInt(Pick<int>(n,n,1));}'),
        ("DormantGuard", 'private T Pick<T>(T a,int n,T b){if(n>0){return a;}return b;} public string Label(int n){return FormatInt(n);}'),
        ("Returns", 'public string Label(int n){if(n<0)return "";return FormatInt(n);}'),
        ("Advance", 'public string Label(int n){var i=n;i++;return FormatInt(i);}'),
        ("Message", 'public string Label(int n){return "id=" + n;}'),
        ("Slice", 'public string Label(int n){return "x🎸abcd"[1..n];}'),
        ("Folded", 'private const string S="x🎸a"[1..^1];public string Label(int n){return S;}'),
        ("GuardRow", 'private record R{int x;int y;}public string Label(int n){return FormatInt(Require(n>0,R(n,1/0)).x);}'),
        ("UnusedRow", 'private record R{int x;}private int Pick(int n){return Require(n>0,R(n)).x;}public string Label(int n){return FormatInt(n);}'),
        ("Header", 'public string Label(int n){var k=n;foreach(char c in "🎸"){k=k+1;}return FormatInt(k);}'),
        ("Each", 'public string Label(int n){var k=0;foreach(var x in Append(int[](),n)){k=k+x;}return FormatInt(k);}'),
        ("EachDormant", 'private int Last(int[] a){var k=0;foreach(int x in a){k=x;}return k;} public string Label(int n){return FormatInt(n);}'),
        ("Dormant", 'private string Tail(string s){return s[1..];}public string Label(int n){return FormatInt(n);}'),
    ]:
        api = source(folder, name + "Api", "namespace Catalog;" + code)
        raw = compile_give("pack", "Catalog", api)
        check(json.loads(raw)["schema"] == "give.module.v21", name)
        mod = folder / (name + ".module")
        mod.write_bytes(raw)
        plan = compile_give("package", "--entry", "Buyer.main", api, app)
        check(compile_give("package", "--module", mod, pin(raw), app) == plan, name)
        for label in ("v4", "v7", "v20"):
            wrong = raw.replace(b"give.module.v21", b"give.module." + label.encode())
            mod.write_bytes(wrong)
            rejected("dotnet", LIBRARY, "package", "--module", mod, pin(wrong), app)
    print("PASS give.module.v21 direct and sealed identity, dormant expressions and relabel refusal")


if __name__ == "__main__":
    with TemporaryDirectory() as name:
        folder = Path(name)
        original_bundle(folder)
        original_array_bundle(folder)
        current(folder)
        modules(folder)
