# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build Library and RequestHost in Release, then run this script from the repository root."""
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from arrays import compile_give as give, pin
from indexing import ROOT, check, source
from primitives import call

FIXTURES = ROOT / "examples/collections/predicates"
NEW = b"give.module.v19"


def seal(name, path):
    data = give("pack", name, path)
    doc = json.loads(data)
    check(doc["schema"] == NEW.decode() and doc["sources"] == [path.read_bytes().decode()], path)
    return data


def compare(folder, library, data, client, *options):
    module = folder / "library.module"
    module.write_bytes(data)
    pinned = give("package", *options, "--module", module, pin(data), client)
    direct = give("package", *options, client, library)
    check(direct == pinned and b"bool(int)" not in pinned, client)
    return pinned


def reject(folder, client, original, mutation, reason, *options):
    check(mutation != original, "Ineffective mutation")
    module = folder / "wrong.module"
    module.write_bytes(mutation)
    give("package", *options, "--module", module, pin(mutation), client, reject=reason)


def runtime(folder):
    library, checks = FIXTURES / "Predicates.gv", FIXTURES / "RateChecks.gv"
    data = seal("Give.Predicates", library)
    doc = json.loads(data)
    check("proofs" not in doc and [f["name"] for f in doc["exports"]] == ["ForAll", "InBounds"] and
          doc["exports"][0]["parameters"][1] == {"name": "predicate", "type": "bool(int)"}, doc)
    package = compare(folder, library, data, checks)
    plan = folder / "checks.json"
    plan.write_bytes(package)
    call(plan, [("Shipping.Built", [], True, None), ("Shipping.Matches", ["6"], True, None),
                ("Shipping.Matches", ["7"], False, None), ("Shipping.ValidRow", ["0"], True, None),
                ("Shipping.ValidRow", ["3"], False, None), ("Shipping.Vacuous", ["0"], True, None),
                ("Shipping.UntilMiss", ["0", "0"], False, None),
                ("Shipping.UntilMiss", ["1", "0"], None, "DivisionByZero")])
    print("Give.Predicates", pin(data), "RateChecks", pin(package))
    module = folder / "library.module"
    give("link", module, pin(data), checks, reject="GV2114")
    give("package", "--legacy-text", "--module", module, pin(data), checks, reject="GV2114")
    give("package", "--module", module, "0" * 64, checks, reject="pin")
    for old in (4, 12, 13, 14, 15, 16, 18):
        reject(folder, checks, data, data.replace(NEW, f"give.module.v{old}".encode()), "GV2114")
    for forged in (data + b" ", data.replace(b'"bool(int)"', b'"bool"'),
                   data.replace(b'"InBounds"', b'"Other"')):
        reject(folder, checks, data, forged, "metadata does not match")
    reject(folder, checks, data, data.replace(b"predicate(j)", b"predicate(true)"), "GV2082")

    build = compare(folder, library, data, FIXTURES / "BuildChecks.gv")
    plan.write_bytes(build)
    call(plan, [("Shipping.Build.Verify", [], True, None)])

    # The callback type belongs to the template, never to an executable signature.
    concrete = source(folder, "Concrete", "namespace Concrete; public bool Run(bool(int) cb){return cb(1);}")
    give("pack", "Concrete", concrete, reject="GV2114")
    raw = library.read_text(encoding="utf-8").split(";", 1)[1]
    private = source(folder, "Private", "namespace Mine;" + raw.replace("public", "private") +
                     " private const int N=1+1; public bool Same(int n){var xs=Append(int[](),n);"
                     "return ForAll<int>(xs,(int i)=>xs[i]==i+N);}")
    local = seal("Mine", private)
    check([e["name"] for e in json.loads(local)["exports"]] == ["Same"], "Private export")
    client = source(folder, "User", "namespace User; import Mine; public bool Run(int n){return Same(n);}")
    compare(folder, private, local, client, "--entry", "User.Run")
    give("pack", "--const-slots", "0", "Mine", private, reject="GV2080")
    reject(folder, client, local, local.replace(NEW, b"give.module.v14"), "GV2114", "--const-slots", "0")


def versions(folder):
    client = source(folder, "User", "namespace User; import Compare; public int Run(int n){return n;}")
    # Older array helpers could compare two integers. Neither the return
    # type bool nor an ordinary local lambda by itself needs a new tag.
    for body, digest in [
        ("public bool Fits<T>(T[] xs,int i){return i<Count(xs);}",
         "88a41d4db7dda2cc6bb1e1ab80bb21fcd10a1f454c9f0bdc334b596b99778b89"),
        ("public int Run(int n){var local=(int i)=>i;return local(n);}",
         "bad2a6612aba613d313ad02b4f61213df356c59c2bb89a87bd0b942079e1c82b")]:
        path = source(folder, "Compare", "namespace Compare; " + body)
        data = give("pack", "Compare", path)
        check(pin(data) == digest, body)
        reject(folder, client, data, data.replace(json.loads(data)["schema"].encode(), NEW), "GV2114")
    for expression in ("i>=0 && i<Count(xs)", "i<0 || i>=Count(xs)", "!(i<0)", "false", "true"):
        path = source(folder, "Range", "namespace Compare; public bool Inside<A>(A[] xs,int i){return " +
                      expression + ";}")
        data = seal("Compare", path)
        compare(folder, path, data, client)
        reject(folder, client, data, data.replace(NEW, b"give.module.v13"), "GV2114")


def proofs(folder):
    colocated = FIXTURES / "Colocated.gv"
    data = seal("Give.Collections", colocated)
    doc = json.loads(data)
    model = give("proofs", colocated)
    check(data.endswith(b'"proofs":' + model + b"}") and [t["name"] for t in doc["theorems"]] == ["OrdinalRead"]
          and doc["proofs"]["theorems"][0]["steps"][0]["kind"] == "Instantiate", "Missing checked evidence")
    client = source(folder, "Client", "namespace Client; import Give.Collections;"
                    " public theorem Read(int[] a,int x) proves a[x]==x {"
                    " requires ForAll<int>(a,(int j)=>a[j]==j); requires InBounds<int>(a,x);"
                    " by Use(OrdinalRead,a,x,0,1); } public int Run(int i){return i;}")
    compare(folder, colocated, data, client)
    module = folder / "library.module"
    give("link", module, pin(data), client, reject="GV2114")
    reject(folder, client, data, data.replace(NEW, b"give.module.v18"), "GV2114")
    reject(folder, client, data, data.replace(b'"Instantiate"', b'"Bogus"'), "metadata does not match")
    # A new digest cannot rescue an implementation whose result does not
    # follow from checking the predicate. Renaming helpers has no such effect.
    reject(folder, client, data, data.replace(b"return false;", b"return true;"), "GV2115")
    renamed = source(folder, "Renamed", colocated.read_text(encoding="utf-8")
                     .replace("ForAll", "Every").replace("InBounds", "HasIndex"))
    check(give("proofs", renamed) == model, "A helper name changed the inferred proof")
    print("Give.Collections", pin(data), "proofs", pin(model))
    library, laws = FIXTURES / "Predicates.gv", FIXTURES / "RateLaws.gv"
    predicates = give("pack", "Give.Predicates", library)
    module = folder / "predicates.module"
    module.write_bytes(predicates)
    give("project-check", "--package", "--module", module, pin(predicates), laws)
    give("project-check", "--package", "--module", module, pin(predicates), FIXTURES / "ImportedOrdinals.gv")
    inferred = source(folder, "Inferred", "namespace Inferred; public theorem Keep(int x) proves x+0==x {}")
    simple = seal("Inferred", inferred)
    reject(folder, client, simple, simple.replace(NEW, b"give.module.v18"), "GV2114")


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        root = Path(directory)
        versions(root)
        runtime(root)
        proofs(root)
    print("PASS v19 predicate modules, pinned and source callers, visibility, proof bytes and prior pins")
