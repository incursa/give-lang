# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Rebuild bundles with explicit writable arguments under their own source reader."""
from pathlib import Path
import sys
from tempfile import TemporaryDirectory

from arrays import bundle, compile_give
from indexing import LIBRARY, PREVIEW, check, source
from primitives import call, rejected


def versions(folder):
    inc = "void Add(mut int amount,int n){amount=amount+n;}"
    start = "int main(int n){var a=7;Add(mut a,n);return a;}"
    private = "namespace App;private "
    for name, text, results in [
        ("Plain", inc + start, [7, 8, 10]),
        ("Dormant", private + inc + "public int main(int n){return n;}", [0, 1, 3]),
        ("Folded", private + inc + "private int Build(){var x=2;Add(mut x,5);return x;}" +
         "private const int Total=Build();public int main(int n){return Total;}", [7, 7, 7]),
        ("Array", private + "void Put(mut int[] a,int n){a=Append(a,n);}" +
         "public int main(int n){var a=int[]();Put(mut a,n);return a[0];}", [0, 1, 3]),
        ("Receiver", private + "record Cell{int amount;mut operation void Count(){self=Cell(self.amount+1);}}" +
         "public int main(int n){var c=Cell(1);for(var i=0;i<n;i++){mut c.Count();}return c.amount;}", [1, 2, 4]),
        ("Together", private + "Y Right<X,Y>(X a,Y b){return b;}private " + inc +
         "public " + start.replace("return a;", "return Right<bool,int>(true,a);"), [7, 8, 10]),
    ]:
        rows = list(zip([0, 1, 3], results))
        app = source(folder, name, text, [{"input": str(n), "value": str(ans)} for n, ans in rows])
        check(compile_give("project-bundle-schema", "--update-source", app).strip() == b"give.bundle.v24", name)
        _, plan = bundle(folder, app, 24)
        if name in ("Folded", "Dormant"):
            check(plan["schema"] == "give.scalar.v1", "unused updater changed the execution profile")
        model = folder / (name + ".json")
        model.write_bytes(compile_give("project-plan", app))
        call(model, [("App.main", [str(n)], str(ans), None) for n, ans in rows], scalar=True)
        for mode in ("--legacy-text", "--rebuild-original"):
            rejected("dotnet", LIBRARY, "project-plan", mode, app)
            target = folder / "rejected.zip"
            rejected(sys.executable, PREVIEW, "bundle", mode, app, target)
            check(not target.exists(), "Published unsupported update source")

    # A theorem or an inline predicate selects v25 even when updates occur.
    # Only the ordinary application should survive in the checked executable.
    law = "public theorem Keep(int x) proves x+0==x { rewrite forward; }"
    marked = private + inc + "public " + start
    original = source(folder, "NoLaw", marked)
    mixed = source(folder, "WithLaw", marked + law, [{"input": "1", "value": "8"}])
    check(compile_give("project-plan", mixed) == compile_give("project-plan", original),
          "Theorem changed the result of an update")
    bundle(folder, mixed, 25)
    compile_give("project-bundle-schema", "--update-source", mixed, reject="give.bundle.v25")
    predicate = ("bool Every<T>(T[] a,bool(int) p){for(var j=0;j<Count(a);j++){"
                 "if(!p(j)){return false;}}return true;}")
    both = source(folder, "WithCheck", private + predicate + "private " + inc +
                  "public int main(int n){var a=Append(int[](),n);var k=n;"
                  "var agree=Every<int>(a,(int i)=>a[i]==k);Add(mut k,1);"
                  "return if(agree){k}else{-1};}", [{"input": "2", "value": "3"}])
    bundle(folder, both, 25)

    # Check archive admission before evaluating a broken initializer.
    stale = source(folder, "Stale", private + inc + "private const int N=1/0;public " + start)
    for feature in ("--record-state-source", "--pair-source", "--array-source", "--no-array-source"):
        compile_give("project-bundle-schema", feature, stale, reject="give.bundle.v24")
    previous = source(folder, "Previous", "namespace App;public int main(int mut){var void=mut;return void;}")
    compile_give("project-bundle-schema", "--update-source", previous, reject="give.bundle.v24")
    check(compile_give("project-bundle-schema", previous).strip() == b"give.bundle.v1", "contextual names")
    print("PASS writable source v24, folded and dormant updaters, receiver loop, arrays, pairs and label checks")


if __name__ == "__main__":
    with TemporaryDirectory() as temp:
        versions(Path(temp))
