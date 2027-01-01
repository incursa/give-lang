# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check source/plan feature selection and ordered type arguments independently."""
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory

from arrays import bundle, compile_give, pin
from indexing import LIBRARY, PREVIEW, ROOT, check, source
from primitives import call, rejected


LIB = ROOT / "examples/collections/Dictionary.gv"
PIN = "19ad2b0c0c77354c9975a167c095bd3fbd133abfd2f91c601b9cdbd54174ac72"


def versions(folder):
    unused = "private B Right<A,B>(A x, B y) {return y;}"
    for name, declarations, body, expected in [
        ("Dormant", unused, "return n;", 1),
        ("Helper", unused, "return Right<bool,int>(true,n);", 7),
        ("Record", "private record Item<A,B>{A left;B right;}",
         "return Item<bool,int>(true,n).right;", 7),
        ("Array", "private record Items<A,B>{A[] left;B[] right;}",
         "return Items<bool,int>(bool[](), Append(int[](),n)).right[0];", 17)
    ]:
        src = "namespace App;" + declarations + "public int main(int n){" + body + "}"
        app = source(folder, name, src, [{"input": "7", "value": "7"}])
        plan = bundle(folder, app, 22)[1]
        check(plan["schema"] == f"give.scalar.v{expected}", (name, plan["schema"]))
        for mode in ("--legacy-text", "--rebuild-original"):
            rejected("dotnet", LIBRARY, "project-plan", mode, app)
            target = folder / "rejected.zip"
            rejected(sys.executable, PREVIEW, "bundle", mode, app, target)
            check(not target.exists(), "Published an unsupported bundle")
        # An older profile must fail before evaluating even a failing const.
        broken = source(folder, "Broken", src + "private const int Bad=1/0;")
        for marker in ("--no-array-source", "--array-source", "--rebuild-original"):
            compile_give("project-bundle-schema", marker, broken, reject="give.bundle.v22")
        compile_give("project-bundle-schema", "--pair-source", broken, reject="Cannot bundle invalid")
    old = source(folder, "Old", "namespace Old;public int main(){return 2;}")
    compile_give("project-bundle-schema", "--pair-source", old, reject="give.bundle.v22")
    plain = source(folder, "Plain", "namespace Plain;public Y Last<X,Y>(X a,Y b){return b;}")
    for name, path in (("Plain", plain), ("Collections", LIB)):
        compile_give("project-check", "--legacy-text", "--pack", name, path, reject="GV2085")
    print("PASS bundle v22, earlier profile refusals, closed plan selection and pre-bind checks")


def clients(folder):
    raw = LIB.read_text(encoding="utf-8")
    sealed = compile_give("pack", "Collections", LIB)
    check(pin(sealed) == PIN, "Review new library pin " + pin(sealed))
    path = folder / "sealed.json"
    path.write_bytes(sealed)
    src = """namespace Shop;
import Collections;
private const Dictionary<char,int> Data=Add<char,int>(Empty<char,int>(),'A',0);
public int Price(char letter){return GetOr<char,int>(Data,letter,-1);}
public int Edit(char letter,int n){
    var newData=Add<char,int>(Data,letter,n);
    return Size<char,int>(newData);
}
public int Change(char letter,int n){
    var newData=Replace<char,int>(Data,letter,n);
    return GetOr<char,int>(newData,letter,-2)-GetOr<char,int>(Data,letter,-1);
}"""
    app = source(folder, "Shop", src)
    direct = compile_give("package", LIB, app)
    check(json.loads(direct)["schema"] == "give.entries.v15", "Retained column loads")
    check(direct == compile_give("package", "--module", path, PIN, app), "Source and module differ")
    out = folder / "menu.json"
    out.write_bytes(direct)
    call(out, [("Shop.Price", ["A"], "0", None), ("Shop.Price", ["a"], "-1", None),
               ("Shop.Edit", ["A", "0"], None, "Contract"), ("Shop.Edit", ["B", "0"], "2", None),
               ("Shop.Change", ["A", "9"], "9", None), ("Shop.Change", ["a", "0"], None, "Contract")])
    # All policy is source. Swap the table and method names. A replacement
    # that changes the hit value must change both the pin and the executable.
    rename = {"Dictionary": "Registry", "Add": "Insert", "GetOr": "Quote", "Find": "Ordinal",
              "Size": "LengthOf", "Empty": "Begin", "Replace<": "Exchange<"}

    def swap(text):
        for old, new in rename.items():
            text = text.replace(old, new)
        return text
    other = source(folder, "Registry", swap(raw))
    client = source(folder, "Users", swap(src))
    alternate = compile_give("package", client, other)
    check(pin(compile_give("pack", "Collections", other)) != PIN, "Template bytes did not change")
    out.write_bytes(alternate)
    call(out, [("Shop.Price", ["A"], "0", None), ("Shop.Price", ["B"], "-1", None)])
    other.write_text(swap(raw).replace("return found;", "return -1;"), encoding="utf-8")
    changed = compile_give("package", client, other)
    check(alternate != changed, "Client ignored changed lookup logic")
    out.write_bytes(changed)
    call(out, [("Shop.Price", ["A"], "-1", None)])
    print("PASS dictionary policy, renamed operations, source and sealed callers, missed and zero prices")


if __name__ == "__main__":
    with TemporaryDirectory() as temp:
        versions(Path(temp))
        clients(Path(temp))
