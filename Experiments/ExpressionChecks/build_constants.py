# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise a closed build through Give, entry hosting and both model encodings."""
from hashlib import sha256
from importlib.util import module_from_spec, spec_from_file_location
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZipFile
import base64
import json
import re
import sys

from indexing import LIBRARY, PREVIEW, ROOT, TOOL, check, run, source
from primitives import call, rejected


def restore(folder, data, profile):
    files = [folder / (profile + "." + ext) for ext in ("json", "gasm", "gmb", "back.json")]
    files[0].write_bytes(data)
    for a, b in zip(files, files[1:]):
        run("dotnet", TOOL, profile, a, b)
    check(files[-1].read_bytes() == data, "model changed while restoring frozen values")
    return files[-1]


def pricing(folder):
    base = ROOT / "examples/pricing"
    build, client = base / "BuildRules.gv", base / "Pricing.gv"
    args = ["dotnet", LIBRARY, "package", "--entry", "Shop.Quote", "--record-entry", "Shop.Rules"]
    package = run(*args, "--const-iterations", "3", "--const-output", "19", client, build)
    check(package == run(*args, build, client), "file order or a larger quota changed pricing")
    names = {p["name"] for b in json.loads(package)["bodies"] for p in b["exports"]}
    check(names == {"Shop.Rules", "Shop.Quote", "Shop.PricingRules.Total"}, names)
    rule = {"type": "PricingRules", "fields": {
        "currency": "USD",
        "standard": {"type": "Tier", "fields": {"minimum": "1", "cents": "125"}},
        "bulk": {"type": "Tier", "fields": {"minimum": "10", "cents": "110"}}}}
    call(restore(folder, package, "records"), [
        ("Shop.Rules", [], rule, None),
        ("Shop.Quote", ["1"], "125 USD", None),
        ("Shop.Quote", ["9"], "1125 USD", None),
        ("Shop.Quote", ["10"], "1100 USD", None),
        ("Shop.Quote", ["0"], None, "Contract"),
        ("Shop.Quote", ["2147483647"], None, "Overflow")])
    for option, cap in (("--const-output", 18), ("--const-iterations", 2), ("--const-slots", 0)):
        run(*args, option, str(cap), client, build, reject="GV2080")
    for before, after, reason in [
            ("Tier(10,", "Tier(1,", "Contract"),
            ("Tier(1, price)", "Tier(1, -1)", "Contract"),
            ("amount - 5", "amount / 0", "DivisionByZero")]:
        changed = source(folder, "BuildRules", build.read_text().replace(before, after))
        run(*args, client, changed, reject=reason)
    print("PASS checked nested publication, portable pricing, discarded builders, faults and exact limits")


def fastid(folder):
    root = ROOT / "examples/fastid"
    builder = (root / "scalars/built/Alphabet.gv").read_text().split("private int Digit(")[0]
    keys, = re.findall(r'^private const string Alphabet = .*;$', (root / "library/Codec.gv").read_text(), re.M)
    app = builder + keys + "\npublic int main(int n){return Letters[n];}\n"
    src = source(folder, "Digits", app)
    options = ["--const-iterations", "107", "--const-output", "58"]
    scalar = run("dotnet", LIBRARY, "project-plan", *options, src)
    check(scalar == run(ROOT / "give", "plan", *options, src), "launcher changed the compiler result")
    run(ROOT / "give", "check", *options, src)
    package = run("dotnet", LIBRARY, "package", *options, src)
    run(ROOT / "give", "check", "--package", *options, src)
    keys = keys.split('"')[1]
    mapping = {key:i for i,key in enumerate(keys)}
    mapping.update(I=1, L=1, O=0)
    table = bytes(mapping.get(chr(i), 255) for i in range(65, 91))
    blob = base64.b64encode(table)
    for data, flat in ((scalar, True), (package, False)):
        check(data.count(blob) == 1 and not any(x in data for x in
              (b"BuildLetters", b"Insert", b"Positions", b"CheckedKeys", b"ReplaceByte", b"Iterate.")),
              "the reverse lookup still contains a builder or duplicate")
        rows = [("Incursa.Ids.main", [str(i)], str(n), None) for i,n in enumerate(table)]
        rows += [("Incursa.Ids.main", [str(n)], None, "Bounds") for n in (-2147483648, -1, 26, 2147483647)]
        if flat:
            path = folder / "scalar.json"
            path.write_bytes(data)
        else:
            path = restore(folder, data, "bytes")
        call(path, rows, flat)
    for mode in ("project-check", "project-plan", "package"):
        for flag, cap in (("--const-iterations",106), ("--const-output",57), ("--const-bytes",0)):
            run("dotnet", LIBRARY, mode, flag, str(cap), src, reject=flag)
        run("dotnet", LIBRARY, mode, "--const-slots", "-1", src, reject="--const-slots")
        run("dotnet", LIBRARY, mode, "--const-slots", "5", "--const-slots", "6", src, reject="Duplicate")
    swapped = source(folder, "Digits", app.replace("9ABC", "9BAC"))
    change = run("dotnet", LIBRARY, "project-plan", swapped)
    check(change == scalar.replace(blob, base64.b64encode(bytes((11, 10)) + table[2:])),
          "a change to the encoder must update exactly the corresponding table data")
    invalid = source(folder, "Digits", app.replace("9ABC", "9AAC"))
    run("dotnet", LIBRARY, "project-check", invalid, reject="Contract")
    print("PASS 26 encoder-derived digits, source edits, 107 compile visits, no deployed builders")


def sequences(folder):
    declaration = r'''private lines Produce(){return SplitLines("é\r\n🦋\n");}
private const lines Names=Produce();'''
    values = ["é", "🦋", ""]
    lines = source(folder, "Catalog", "namespace Catalog;\n" + declaration + "\n" + r'''
public record Sheet { lines rows; requires Valid; }
private bool Valid(lines rows){return Count(rows)==3;}
public record Book { Sheet sheet; bytes stamp; }
public const Book Saved=Book(Sheet(Names),Byte(65));
public int main(){return Count(Saved.sheet.rows);}
''')
    args = ("dotnet", LIBRARY, "package", "--entry", "Catalog.main", "--record-entry", "Catalog.Saved")
    data = run(*args, "--const-output", "37", lines)
    check(json.loads(data)["schema"] == "give.entries.v14" and
          b"Produce" not in data and b"SplitLines" not in data and b"Valid" not in data, "build code leaked")
    expected = dict(type="Book", fields=dict(
        sheet=dict(type="Sheet", fields=dict(rows=values)), stamp="QQ=="))
    call(restore(folder, data, "lines"), [
        ("Catalog.main", [], "3", None), ("Catalog.Saved", [], expected, None)])
    run(*args, "--const-output", "36", lines, reject="--const-output")
    invalid = source(folder, "Missing", lines.read_text().replace("==3", "==4"))
    run(*args, invalid, reject="Contract")
    path = folder / "frozen.json"
    path.write_bytes(run("dotnet", LIBRARY, "project-plan", lines))
    check(json.loads(path.read_bytes())["schema"] == "give.scalar.v16", "line scalar tag")
    call(path, [("Catalog.main",[], "3", None)], True)
    run(ROOT / "give", "explain-plan", path, reject="cannot lower Lines")
    run("dotnet", LIBRARY, "project-plan", "--rebuild-original", lines, reject="GV2015")

    # Bundle compatibility describes source capabilities. A dormant declaration
    # needs a capable compiler, even when its result never enters the model.
    spec = spec_from_file_location("tools", PREVIEW)
    tools = module_from_spec(spec)
    spec.loader.exec_module(tools)
    flat = declaration.replace("private ", "")
    dormant = source(folder, "Frozen", "int main(int n){return n;}" + flat,
                     [dict(input="7",value="7")])
    bundle = folder / "frozen.zip"
    run(sys.executable, PREVIEW, "bundle", dormant, bundle)
    run(sys.executable, PREVIEW, "verify", bundle)
    with ZipFile(bundle) as z:
        files = {k:z.read(k) for k in z.namelist() if k not in ("plan.json", "bundle.json")}
        check(json.loads(z.read("bundle.json"))["schema"] == "give.bundle.v19", "line bundle")
        plan = z.read("plan.json")
        check(json.loads(plan)["schema"] == "give.scalar.v1", "unused lines changed scalar model")
    bundle.write_bytes(tools.bundle(dormant.name, files, plan, "give.bundle.v18"))
    run(sys.executable, PREVIEW, "verify", bundle, reject="give verify failed")

    for scoped in (False, True):
        prefix = "namespace Rows; " if scoped else ""
        expose = "public " if scoped else ""
        lib = source(folder, "Rows", prefix + (declaration if scoped else flat) + expose + "lines All(){return Names;}")
        client = source(folder, "Read", ("namespace Read; import Rows; public " if scoped else "")
                        + "lines main(){return All();}")
        module = folder / "rows.module"
        binary = run("dotnet", LIBRARY, "pack", "Rows", lib)
        check(json.loads(binary)["schema"] == "give.module.v10", "line module tag")
        module.write_bytes(binary)
        pin = sha256(binary).hexdigest()
        path.write_bytes(run("dotnet", LIBRARY, "link", module, pin, client))
        call(path, [("Read.main", [], values, None)], True)
        if scoped:
            package = run("dotnet", LIBRARY, "package", "--module", module, pin, client)
            imported = folder / "imported"
            imported.mkdir()
            call(restore(imported, package, "lines"), [("Read.main", [], values, None)])
        old = binary.replace(b"give.module.v10", b"give.module.v9")
        module.write_bytes(old)
        run("dotnet", LIBRARY, "link", module, pin, client, reject="pin")
        run("dotnet", LIBRARY, "link", module, sha256(old).hexdigest(), client, reject="metadata does not match")
    print("PASS frozen lines, nested publication, model round trips, dormant bundle and module downgrades")


def source_pins(folder):
    spec = spec_from_file_location("tools", PREVIEW)
    tools = module_from_spec(spec)
    spec.loader.exec_module(tools)
    decl = ("int Build(int n){var amount=0;for(var i=0;i<n;i++){amount=amount+5;}return amount;}"
            "const int X=Build(3);")
    src = source(folder, "Dormant", "int main(int n){return n;}" + decl, [dict(input="7",value="7")])
    bundle = folder / "bundle.zip"
    run(sys.executable, PREVIEW, "bundle", src, bundle)
    run(sys.executable, PREVIEW, "verify", bundle)
    with ZipFile(bundle) as z:
        files = {k:z.read(k) for k in z.namelist() if k not in ("plan.json", "bundle.json")}
        check(json.loads(z.read("bundle.json"))["schema"] == "give.bundle.v18", "new bundle tag")
        plan = z.read("plan.json")
        check(json.loads(plan)["schema"] == "give.scalar.v1", "dormant builder changed the executable")
    bundle.write_bytes(tools.bundle(src.name, files, plan, "give.bundle.v17"))
    run(sys.executable, PREVIEW, "verify", bundle, reject="give verify failed")
    for flag in ("--legacy-text", "--rebuild-original"):
        rejected("dotnet", LIBRARY, "project-plan", flag, src)

    for scoped in (False, True):
        prefix = "namespace Lib; " if scoped else ""
        expose = "public " if scoped else ""
        lib = source(folder, "Lib", prefix + decl + expose + "int Value(){return X;}")
        module = folder / "lib.json"
        binary = run("dotnet", LIBRARY, "pack", "Lib", lib)
        module.write_bytes(binary)
        exact = ["--const-iterations", "3", "--const-output", "4"]
        small = ["--const-iterations", "2"]
        check(run("dotnet", LIBRARY, "pack", *exact, "Lib", lib) == binary, "module policy changed bytes")
        run("dotnet", LIBRARY, "pack", *small, "Lib", lib, reject="--const-iterations")
        run("dotnet", LIBRARY, "project-check", "--pack", *small, "Lib", lib, reject="--const-iterations")
        pin = sha256(binary).hexdigest()
        check(json.loads(binary)["schema"] == "give.module.v9", "new library tag")
        consumer = source(folder, "Consumer", ("namespace App; import Lib; public " if scoped else "")
                          + "int main(){return Value();}")
        linked = run("dotnet", LIBRARY, "link", module, pin, consumer)
        check(run("dotnet", LIBRARY, "link", *exact, module, pin, consumer) == linked, "link policy changed bytes")
        run("dotnet", LIBRARY, "link", *small, module, pin, consumer, reject="--const-iterations")
        run("dotnet", LIBRARY, "project-check", "--link", *small, module, pin, consumer, reject="--const-iterations")
        if scoped:
            run(ROOT / "give", "check", "--pack", *exact, "Lib", lib)
            run(ROOT / "give", "link", *small, module, pin, consumer, reject="--const-iterations")
            run(ROOT / "give", "check", "--link", *exact, module, pin, consumer)
        out = folder / "linked.json"
        out.write_bytes(linked)
        call(out, [("App.main",[], "15", None)], True)
        if scoped:
            package = run("dotnet", LIBRARY, "package", "--module", module, pin, consumer)
            check(run("dotnet", LIBRARY, "package", *exact, "--module", module, pin, consumer) == package,
                  "package policy changed bytes")
            run("dotnet", LIBRARY, "package", *small, "--module", module, pin, consumer,
                reject="--const-iterations")
            out.write_bytes(package)
            call(out, [("App.main",[], "15", None)])
        lowered = binary.replace(b"give.module.v9", b"give.module.v8")
        module.write_bytes(lowered)
        run("dotnet", LIBRARY, "link", module, pin, consumer, reject="pin")
        run("dotnet", LIBRARY, "link", module, sha256(lowered).hexdigest(), consumer, reject="metadata does not match")
    print("PASS v18 dormant bundle, v9 flat and scoped links, retained import, downgrade and stale pin rejection")


if __name__ == "__main__":
    with TemporaryDirectory() as temp:
        folder = Path(temp)
        pricing(folder)
        fastid(folder)
        source_pins(folder)
        sequences(folder)
