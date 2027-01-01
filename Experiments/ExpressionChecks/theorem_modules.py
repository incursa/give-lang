# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run from repo root after building Experiments/Library in Release mode."""
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from arrays import compile_give as give, pin
from indexing import check, source

SCHEMA = b"give.module.v18"
STEP = "theorem KeepLeft(int x) proves x+0 == x { by AddZero(x); }"


def seal(name, *paths):
    data = give("pack", name, *paths)
    doc = json.loads(data)
    check(doc["schema"] == SCHEMA.decode() and doc["name"] == name, name)
    check(doc["sources"] == sorted(p.read_text(encoding="utf-8") for p in paths), name)
    model = give("proofs", *paths)
    check(doc["proofs"] == json.loads(model) and data.endswith(b'"proofs":' + model + b'}'),
          "Expected exact checked model bytes")
    print(name, "module", pin(data), "proofs", pin(model))
    return data


def examples(folder):
    # Explicit arithmetic proofs stay on v18, independent of predicate syntax.
    for name, public in [("Add", ["KeepLeft"]), ("Bundle", ["KeepLeft", "Again"])]:
        text = f"namespace {name}; public " + STEP.replace(" }", " rewrite forward; }")
        if len(public) == 2:
            text += " public theorem Again(int n) proves n+0==n { by Use(KeepLeft,n); rewrite forward; }"
        path = source(folder, name, text)
        data = seal(name, path)
        doc = json.loads(data)
        check(not doc["exports"] and [t["name"] for t in doc["theorems"]] == public, name)
        check(doc["theorems"] == [
            dict(name=t["name"].split(".")[-1], parameters=t["parameters"], rewrite="forward")
            for t in doc["proofs"]["theorems"]], name)
        module = folder / (name + ".module")
        module.write_bytes(data)
        client = source(folder, "Client", f"namespace Client; import {name}; public int Run(int n){{return n;}}")
        check(give("package", "--module", module, pin(data), client) == give("package", client, path), name)
        give("package", "--module", module, "0" * 64, client, reject="pin")
        give("link", module, pin(data), client, reject="GV2114")
        give("package", "--legacy-text", "--module", module, pin(data), client, reject="GV2114")
        give("project-check", "--legacy-text", "--pack", name, path, reject="GV2114")


def mixed(folder):
    law = source(folder, "Law", "namespace Math; public theorem PlusZero(int n) proves n+0==n "
                 "{ by Use(KeepLeft,n); rewrite forward; }")
    code = ("namespace Math; private " + STEP + " internal " + STEP.replace("KeepLeft", "Hidden") +
            " private const int N=3+1; public int Plus(int n){return n+N;}")
    impl = source(folder, "Impl", code)
    data = seal("Math", law, impl)
    doc = json.loads(data)
    check([t["name"] for t in doc["theorems"]] == ["PlusZero"] and
          [e["name"] for e in doc["exports"]] == ["Plus"] and
          [t["name"] for t in doc["proofs"]["theorems"]] == ["Math.KeepLeft", "Math.PlusZero"],
          "Public surface or required private lemma")
    check(data == give("pack", "Math", impl, law), "Source order changed the module")
    module = folder / "Mixed.module"
    module.write_bytes(data)
    client_code = ("namespace Client; import Math; public theorem Again(int n) proves n+0==n "
                   "{ by Use(PlusZero,n); } public int Run(int n){return Plus(n);}")
    client = source(folder, "Client", client_code)
    executable = give("package", "--module", module, pin(data), client)
    check(executable == give("package", "--entry", "Client.Run", client, law, impl), "Pinned/source mismatch")
    check(b"PlusZero" not in executable and b"KeepLeft" not in executable, "Proof leaked into executable")
    for inaccessible in ("KeepLeft", "Hidden"):
        wrong = source(folder, "Wrong", client_code.replace("PlusZero", inaccessible))
        give("package", "--module", module, pin(data), wrong, reject="GV2113")

    def reject(altered, error, *limits):
        check(altered != data, "Ineffective mutation")
        module.write_bytes(altered)
        give("package", *limits, "--module", module, pin(altered), client, reject=error)

    # Re-pin each forgery. Alter source and each metadata surface separately.
    for altered in (data + b" ", data.replace(b'"PlusZero"', b'"Fake"'),
                    data.replace(b'"Plus"', b'"Other"'), data.replace(b'"AddZero"', b'"Bogus"'),
                    data.replace(b'"parameters":[{"name":"n"', b'"parameters":[{"name":"m"', 1),
                    data.replace(b"private theorem KeepLeft", b"public theorem KeepLeft")):
        reject(altered, "metadata does not match")

    # A genuine initializer exhausts this budget. Even with all theorem
    # metadata removed the old tag must fail on declarations before that work.
    zero = ("--const-slots", "0")
    give("pack", *zero, "Math", impl, law, reject="GV2080")
    stripped = data.split(b',"theorems":', 1)[0] + b"}"
    for v in range(1, 18):
        label = f"give.module.v{v}".encode()
        reject(data.replace(SCHEMA, label), "GV2114", *zero)
        if 4 <= v <= 16:
            reject(stripped.replace(SCHEMA, label), "GV2114", *zero)
    dual = stripped[:-1] + b',"source":"const int D=4+1; int Plus(int n){return n+D;}"}'
    reject(dual.replace(SCHEMA, b"give.module.v1"), "Cannot mix", *zero)
    bare = source(folder, "Bare", "namespace Math; private const int N=3+1; public int Plus(int n){return n+N;}")
    ordinary = give("pack", "Math", bare)
    reject(ordinary.replace(json.loads(ordinary)["schema"].encode(), SCHEMA), "GV2114", *zero)
    bad = source(folder, "Bad", code.replace("Hidden(int x) proves x+0", "Hidden(int x) proves x+1"))
    give("pack", *zero, "Math", law, bad, reject="GV2112")


def boundaries(folder):
    flat = source(folder, "Flat", STEP)
    give("pack", "Flat", flat, reject="GV2114")
    generic = source(folder, "Generic", "namespace Generic; public " + STEP + " private T Echo<T>(T x){return x;}")
    give("pack", "Generic", generic, reject="GV2114")
    hidden = source(folder, "Hidden", "namespace Hidden; private " + STEP)
    give("pack", "Hidden", hidden, reject="public declarations")
    dormant = source(folder, "Dormant", "namespace Dormant; private " + STEP + " public int Keep(int n){return n;}")
    sealed = json.loads(seal("Dormant", dormant))
    check(not sealed["theorems"] and not sealed["proofs"]["theorems"], "Private proof became public")
    # Exact pins captured before v18. An old record name remains legal.
    for name, text, digest in [
        ("Plain", "int Keep(int n){return n;}",
         "ecf567209233368a87e25816bc65343eea6a589224e0267b60800f902f6ded75"),
        ("Name", "namespace Name; record theorem {int v;} public int Keep(int n) {return theorem(n).v;}",
         "35e634c74850743178b216bf8a887682ced6cbfe51afb68eb9b59912653c8499"),
        ("State", "namespace State; private record R{int x;} public int Total(int n){var r=R(1);"
         "for(var i=0;i<n;i++){r=R(r.x+i);}return r.x;}",
         "a19b8a312e4777852249465a9c4c01a6dcd3647da621ccf86fafbee14ae094bf")]:
        data = give("pack", name, source(folder, name, text))
        check(pin(data) == digest, name)
        module = folder / "Old.module"
        module.write_bytes(data)
        header = "" if name == "Plain" else f"namespace User; import {name}; private "
        consumer = source(folder, "User", header + STEP + " int main(int n){return n;}")
        give("link", module, digest, consumer, reject="GV2114")


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        root = Path(directory)
        examples(root)
        mixed(root)
        boundaries(root)
    print("PASS v18 theorem modules, source/pin parity, visibility, version and canonical byte checks")
