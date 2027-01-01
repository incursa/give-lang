# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Verify source-profile replay and proof admission on executable paths."""
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from arrays import bundle, compile_give
from indexing import check, source, ROOT

LAW = "public theorem Sum(int n) proves n + 0 == n { rewrite forward; }"
CODE = "public int main(int n){return n+0;}"
PREDICATES = (ROOT / "examples/collections/predicates/Predicates.gv").read_text()
LOCAL = PREDICATES.split(";", 1)[1].replace("public bool", "private bool")


def versions(folder):
    ordinary = source(folder, "Ordinary", "namespace App; " + CODE)
    expected = compile_give("project-plan", ordinary)
    compile_give("project-bundle-schema", "--predicate-source", ordinary, reject="give.bundle.v25")
    for name, code in [
        ("Law", LAW + CODE),
        ("Dormant", LOCAL + CODE),
        ("Both", LOCAL + LAW + CODE),
        ("WithLoop", LAW + "private record R{int x;} private int S(int n){var q=R(n);"
         "for(var i=0;i<n;i++){q=R(i);}return q.x;}" + CODE),
        ("Predicate", LOCAL + "public int main(int n){var a=Append(int[](),n);"
         "return if(ForAll<int>(a,(int j)=>a[j]==n)){n}else{42};}"),
        ("Bounds", "private bool Test<T>(T[] a,int k){return k>=0 && k<Count(a);}" + CODE),
    ]:
        app = source(folder, name, "namespace App; " + code,
                     [{"input": str(i), "value": str(i)} for i in [-7, 0, 1, 5]])
        check(compile_give("project-bundle-schema", "--predicate-source", app).strip() ==
              b"give.bundle.v25", name)
        _, decoded = bundle(folder, app, 25)
        plan = compile_give("project-plan", app)
        check(decoded == json.loads(plan), name)
        if name != "Predicate":
            check(plan == expected, ("proof or dormant body leaked into plan", name))
        for flag in ["--legacy-text", "--rebuild-original"]:
            compile_give("project-plan", flag, app, reject="GV")
        for flag in ["--record-state-source", "--pair-source", "--array-source", "--no-array-source"]:
            compile_give("project-bundle-schema", flag, app, reject="give.bundle.v25")

    # Earlier unary array comparisons and contextual names retain their tags.
    for name, code, version in [
        ("Previous", "private bool Full<T>(T[] a){return Count(a)>0;}" + CODE, 21),
        ("Identifier", "private record theorem{int x;} public int main(int n){return theorem(n).x;}", 1)
    ]:
        app = source(folder, name, "namespace App; " + code)
        check(compile_give("project-bundle-schema", app).strip() == f"give.bundle.v{version}".encode(), name)
        compile_give("project-bundle-schema", "--predicate-source", app, reject="give.bundle.v25")


def admissions(folder):
    bad = LAW.replace("+ 0", "+ 1")
    for name in ["Lookup", "Inventory"]:
        text = (ROOT / f"examples/tables/{name}.gv").read_text()
        invalid = source(folder, name, text + "\n" + bad)
        destination = folder / (name + ".out")
        compile_give("project-check", "--const-iterations", "0", invalid, reject="GV2115")
        compile_give("freeze", "--const-iterations", "0", invalid, destination, reject="GV2115")
        check(not destination.exists(), "Invalid theorem published data")
        repaired = source(folder, name, text + "\n" + LAW)
        compile_give("project-check", "--const-iterations", "0", repaired, reject="GV2080")

    bare = source(folder, "Bare", "namespace App; " + LAW)
    compile_give("project-check", bare)
    compile_give("project-plan", bare, reject="GV4012")
    compile_give("project-check", "--package", bare)
    compile_give("package", bare, reject="no application entries")
    compile_give("package", "--proofs", bare, bare, reject="specialize")
    compile_give("package", "--specialize", "--proofs", bare, bare, reject="no application entries")
    compile_give("proofs", ROOT / "examples/collections/predicates/RateLaws.gv", reject="GV2113")

    # A malformed or unsupported theorem cannot hide inside an unused helper.
    app = source(folder, "Bad", "namespace App; " + CODE + bad)
    for op in ["project-plan", "project-check", "package", "proofs"]:
        compile_give(op, app, reject="GV2115")


if __name__ == "__main__":
    with TemporaryDirectory() as tmp:
        versions(Path(tmp))
        admissions(Path(tmp))
    print("PASS theorem and callback bundles, previous syntax, frozen admission and entry isolation")
