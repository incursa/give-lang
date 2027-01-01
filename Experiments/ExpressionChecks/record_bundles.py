# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Replay current source bundles with ordinary record locals across loop backedges."""
from pathlib import Path
import sys
from tempfile import TemporaryDirectory

from arrays import bundle, compile_give
from indexing import LIBRARY, PREVIEW, check, source
from primitives import call, rejected


def versions(folder):
    flat = "record Cell{int x;}"
    local = "namespace App;private " + flat
    step = "var c=Cell(7);for(var i=0;i<n;i++){c=Cell(c.x+i);}return c.x;"
    ordinary = "public int main(int n){" + step + "}"
    for name, text, answers in [
        ("Flat", flat + "int main(int n){" + step + "}", [7, 7, 10]),
        ("Scoped", local + ordinary, [7, 7, 10]),
        ("Dormant", local + "private int Other(int n){" + step +
         "}public int main(int n){return n;}", [0, 1, 3]),
        ("Folded", local + "private int Total(int n){" + step +
         "}private const int Value=Total(3);public int main(int n){return Value;}", [10, 10, 10]),
        ("Together", local + "public int main(int n){var c=Cell(1);var a=int[]();" +
         "for(var i=0;i<n;i++){c=Cell(c.x+i);a=Append(a,c.x);}return Count(a)+c.x;}", [1, 2, 7]),
        ("WithPairs", local + "private Y Right<X,Y>(X a,Y b){return b;}" +
         ordinary.replace("return c.x;", "return Right<bool,int>(true,c.x);"), [7, 7, 10]),
    ]:
        rows = list(zip([0, 1, 3], answers))
        app = source(folder, name, text, [{"input": str(n), "value": str(ans)} for n, ans in rows])
        profile = compile_give("project-bundle-schema", "--record-state-source", app).strip()
        check(profile == b"give.bundle.v23", (name, profile))
        # All prior schemas (including pair and array archives) rehash the
        # same payloads correctly. Their replay contract still excludes it.
        _, plan = bundle(folder, app, 23)
        if name == "Dormant":
            check(plan["schema"] == "give.scalar.v1", "Dormant loop leaked into the executable")
        model = folder / (name + ".json")
        model.write_bytes(compile_give("project-plan", app))
        call(model, [("App.main", [str(n)], str(ans), None) for n, ans in rows], scalar=True)
        for mode in ("--legacy-text", "--rebuild-original"):
            rejected("dotnet", LIBRARY, "project-plan", mode, app)
            target = folder / "rejected.zip"
            rejected(sys.executable, PREVIEW, "bundle", mode, app, target)
            check(not target.exists(), "Published a bundle for unsupported lowering")
    for name, text, profile in [
        ("Scalar", "namespace App;public int main(int n){return n;}", 1),
        ("ArrayBag", "namespace App;private record Bag{int[] values;}" +
         "public int main(int n){var b=Bag(int[]());for(var i=0;i<n;i++){" +
         "b=Bag(Append(b.values,i));}return Count(b.values);}", 21),
        ("Pair", "namespace App;private Y Right<X,Y>(X a,Y b){return b;}" +
         "public int main(int n){return Right<bool,int>(true,n);}", 22),
    ]:
        app = source(folder, name, text)
        compile_give("project-bundle-schema", "--record-state-source", app, reject="give.bundle.v23")
        check(compile_give("project-bundle-schema", app).strip() ==
              f"give.bundle.v{profile}".encode(), name)
    print("PASS record loop bundles, flat, scoped, dormant, folded, mixed storage and earlier profiles")


if __name__ == "__main__":
    with TemporaryDirectory() as temp:
        versions(Path(temp))
