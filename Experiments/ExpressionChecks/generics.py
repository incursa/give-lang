# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Closed specialization, source versions, relocation and actual consumers."""
import json
import sys
from hashlib import sha256
from importlib.util import module_from_spec, spec_from_file_location
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from indexing import LIBRARY, PREVIEW, ROOT, check, run, source
from primitives import call
from build_constants import restore


def compile_give(*args, **kwargs):
    return run("dotnet", LIBRARY, *args, **kwargs)


def bundle(folder, app):
    spec = spec_from_file_location("tools", PREVIEW)
    tools = module_from_spec(spec)
    spec.loader.exec_module(tools)
    dest = folder / (app.name + ".zip")
    run(sys.executable, PREVIEW, "bundle", app, dest)
    run(sys.executable, PREVIEW, "verify", dest)
    with ZipFile(dest) as archive:
        meta = json.loads(archive.read("bundle.json"))
        check(meta["schema"] == "give.bundle.v20", meta)
        files = {name: archive.read(name) for name in archive.namelist()
                 if name not in ("plan.json", "bundle.json")}
        plan = archive.read("plan.json")
    dest.write_bytes(tools.bundle(app.name, files, plan, "give.bundle.v19"))
    run(sys.executable, PREVIEW, "verify", dest, reject="give verify failed")
    for flag in ("--legacy-text", "--rebuild-original"):
        compile_give("project-plan", flag, app, reject="GV2085")
    return plan


def postage(folder):
    app = ROOT / "examples/generics/Postage.gv"
    src = app.read_text()
    model = compile_give("package", app)
    check(json.loads(model)["exports"] == ["Postage.main"], "leaked private helper")
    restored = restore(folder, model, "owned")
    cases = [("Postage.main", [str(n)], "75" if 0 < n <= 50 else "120" if n > 0 else None,
              None if n > 0 else "Contract") for n in (-1, 0, 1, 50, 51, 2147483647)]
    call(restored, cases)
    app_plan = folder / "postage.json"
    app_plan.write_bytes(bundle(folder, app))
    call(app_plan, cases, True)
    for old, replacement, failure in (("true,", "false,", "Contract"),
                                      ("Rate(120)", "Rate(1/0)", "DivisionByZero"),
                                      ("Rate(75)", "Rate(0)", "Contract")):
        # Publishing the second field still checks it when only the first
        # one is selected by every runtime request.
        changed = src.replace("grams <= 50", "true").replace(old, replacement, 1)
        bad = source(folder, "Changed", changed)
        for mode in ("project-plan", "package"):
            compile_give(mode, bad, reject=failure)
    compile_give("project-plan", "--const-output", "0", app, reject="GV2080")
    print("PASS generic postage, six scalar and package outcomes, nested validators and discarded arms")


def slots(folder):
    app = ROOT / "examples/generics/Slots.gv"
    model = compile_give("package", app)
    check(json.loads(model)["exports"] == ["Tickets.main"], "private templates escaped")
    cases = [("Tickets.main", [str(i)], str({0: 25, 1: 42}.get(i, -1)), None)
             for i in (-2147483648, -1, 0, 1, 2, 2147483647)]
    call(restore(folder, model, "characters"), cases)
    plan = folder / "slots.json"
    plan.write_bytes(bundle(folder, app))
    call(plan, cases, True)
    print("PASS immutable ticket updates and shared string and integer operations")


def pinned(folder):
    template = "private T Id<T>(T a){return a;}"
    for i, extra in enumerate((template, "private record Box<T>{T item;}")):
        app = source(folder, "Dormant" + str(i), "namespace Dormant;" + extra +
                     "public int main(int n){return n;}", [{"input": "7", "value": "7"}])
        check(json.loads(bundle(folder, app))["schema"] == "give.scalar.v1", "changed identity model")
    library = source(folder, "Stock", """namespace Stock;
private record Item { int value; }
private T Id<T>(T a){return a;}
private const Item Hidden = Id<Item>(Item(5));
private int Read(Item cell) {return cell.value;}
public int Cost(int n){return Read(Id<Item>(Hidden))+Id<int>(n);}
""")
    client = source(folder, "Cart", """namespace Cart; import Stock;
private record Item { int other; }
private T Id<T>(T a){return a;}
public int main(int n){return Cost(Id<int>(n));}""")
    cases = [("Cart.main", ["3"], "8", None), ("Cart.main", ["2147483647"], None, "Overflow")]
    module = folder / "stock.module"
    binary = compile_give("pack", "Stock", library)
    module.write_bytes(binary)
    pin = sha256(binary).hexdigest()
    data = json.loads(binary)
    check(data["schema"] == "give.module.v11" and [row["name"] for row in data["exports"]] == ["Cost"], data)
    linked = folder / "linked.json"
    linked.write_bytes(compile_give("link", module, pin, client))
    call(linked, cases, True)
    retained = folder / "entries.json"
    retained.write_bytes(compile_give("package", "--module", module, pin, client))
    check(compile_give("package", "--entry", "Cart.main", client, library) == retained.read_bytes(), "source and module differ")
    call(retained, cases)
    old = binary.replace(b"give.module.v11", b"give.module.v10")
    module.write_bytes(old)
    compile_give("link", module, pin, client, reject="pin")
    compile_give("link", module, sha256(old).hexdigest(), client, reject="metadata does not match")
    flat = source(folder, "Flat", template.replace("private ", "") + "int Echo(int x){return x;}")
    compile_give("pack", "Flat", flat, reject="GV2085")
    print("PASS dormant helper and record sources, scoped module, hidden owner, stale pin and old labels")


def aliases(folder):
    lib = source(folder, "Special", """namespace Special;
private T Keep<T>(T x){return x;}
public int Answer(){return Length(Keep<string>("ok"))+(int)Keep<uint>(7U);}
""")
    client = source(folder, "Alias", """namespace Alias; import Special;
private record uint { int n; }
private record string { int x; }
public int main(){return Answer()+uint(1).n+string(2).x;}""")
    module = folder / "special.module"
    module.write_bytes(compile_give("pack", "Special", lib))
    pin = sha256(module.read_bytes()).hexdigest()
    linked = folder / "alias.json"
    linked.write_bytes(compile_give("link", module, pin, client))
    cases = [("Alias.main", [], "12", None)]
    call(linked, cases, True)
    linked.write_bytes(compile_give("package", "--module", module, pin, client))
    call(linked, cases)
    print("PASS caller records named string and uint alongside concrete primitive specializations")


def names(folder):
    # Both raw name paths are legal. A closed helper must never steal
    # a callable in a child namespace, including during const evaluation.
    parent = source(folder, "Demo", """namespace Demo;
import Demo.Id;
private T Id<T>(T x){return x;}
private int Id_of_int(int n){return n+2;}
private const int C=Id<int>(of_int(3));
public int main(int n){return Id<int>(n)+C+Id_of_int(1);}
""")
    child = source(folder, "Nested", "namespace Demo.Id; public int of_int(int n){return n+9;}")
    package = folder / "joined.json"
    package.write_bytes(compile_give("package", parent, child))
    check(compile_give("package", child, parent) == package.read_bytes(), "source order altered binding")
    call(package, [("Demo.main", ["2"], "17", None), ("Demo.Id.of_int", ["2"], "11", None)])
    clash = source(folder, "Clash", """namespace Demo;
private static class Id { int of_int(int n){return n;} }
public int main(int n){return Id.of_int(n);}
""")
    for a, b in ((clash, child), (child, clash)):
        compile_give("package", a, b, reject="GV4015")
    print("PASS specialization and static method names across adjacent namespaces")


def frozen(folder):
    text = (ROOT / "examples/tables/Lookup.gv").read_text()
    text = text.replace("FreezePages(64", "FreezePages(Keep<int>(2)").replace(
        "return data;", "return Keep<bytes>(data);") + "private T Keep<T>(T x){return x;}\n"
    path = source(folder, "Lookup", text)
    dest = folder / "tables"
    compile_give("freeze", path, dest)
    check(not any(b"Keep" in p.read_bytes() for p in dest.iterdir()), "builder retained")
    print("PASS generic page and count specializations absent from frozen deployment")


if __name__ == "__main__":
    with TemporaryDirectory() as scratch:
        for test in (postage, slots, pinned, aliases, names, frozen):
            sub = Path(scratch) / test.__name__
            sub.mkdir()
            test(sub)
