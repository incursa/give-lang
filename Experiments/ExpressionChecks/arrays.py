# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Source profiles for inline array storage. Run from the repository root with Python 3."""
from hashlib import sha256
from importlib.util import module_from_spec, spec_from_file_location
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from indexing import LIBRARY, PREVIEW, check, run, source
from primitives import call, rejected


def compile_give(*args, **kwargs):
    return run("dotnet", LIBRARY, *args, **kwargs)


def pin(data):
    return sha256(data).hexdigest()


def bundle(folder, app, version):
    dest = folder / (app.name + ".zip")
    run(sys.executable, PREVIEW, "bundle", app, dest)
    run(sys.executable, PREVIEW, "verify", dest)
    with ZipFile(dest) as archive:
        header = json.loads(archive.read("bundle.json"))
        check(header["schema"] == "give.bundle.v" + str(version), header)
        files = {name: archive.read(name) for name in archive.namelist()
                 if name not in ("plan.json", "bundle.json")}
        plan = archive.read("plan.json")
    # Recompute the complete manifest and ZIP. A stale source version must
    # fail even if every payload hash and every offset is canonical.
    spec = spec_from_file_location("tools", PREVIEW)
    tools = module_from_spec(spec)
    spec.loader.exec_module(tools)
    # Legacy v1..5 inputs with the current layout also have a valid v6
    # encoding. In particular a plain identity has identical plan bytes.
    if version == 1 and app.stem == "Identity":
        current = folder / "current.zip"
        current.write_bytes(tools.bundle(app.name, files, plan, "give.bundle.v6"))
        run(sys.executable, PREVIEW, "verify", current)
    feature_labels = (21, 22, 23, 24, 25, 26, 27)
    for wrong in ((1, 6, 20) + feature_labels if version >= 21 else feature_labels):
        if wrong == version:
            continue
        forged = folder / "wrong.zip"
        forged.write_bytes(tools.bundle(app.name, files, plan, "give.bundle.v" + str(wrong)))
        run(sys.executable, PREVIEW, "verify", forged, reject="give verify failed")
    return pin(dest.read_bytes()), json.loads(plan)


def bad_module(folder, data, client, message):
    module = folder / "bad.module"
    module.write_bytes(data)
    compile_give("package", "--module", module, pin(data), client, reject=message)


def guards(folder):
    # Digests captured without array source support. An index expression
    # alone does not select an array syntax profile.
    modules = (
        ("Flat", "int Keep(int n){return n;}", 1,
         "ed1567bae63bc1c38adb52b1d558773d4fbb5050f4de6eb0e379094d50232f90"),
        ("Old", "namespace Old;public int Keep(int n){return n;}", 4,
         "fd4757410003e971ee1ca9c7f30b4446415ce216ddf2bbf364e3dca4b65449a8"),
        ("Hidden", "namespace Hidden;private T Pass<T>(T x){return x;}public int Keep(int n){return Pass<int>(n);}", 11,
         "fdc1649b947a6c47d28ffdc8694af4cf55132e96872fe4d794fc913ca63da234"),
        ("Pure", "namespace Pure;public T Keep<T>(T x){return x;}", 12,
         "3812b11f8a1487e4db00bf6bc57bc0409bfa4529fdf5966b442a1c0e5ea28b87"))
    idle = source(folder, "Idle", "namespace Idle;public int main(int n){return n;}")
    for name, text, version, digest in modules:
        doc = compile_give("pack", name, source(folder, name, text))
        check(pin(doc) == digest, name)
        tag = ("give.module.v" + str(version)).encode()
        for wrong in (b"give.module.v13", b"give.module.v14"):
            bad_module(folder, doc.replace(tag, wrong), idle,
                       "scope" if version == 1 else "schema does not match")
        if version in (1, 4):
            module = folder / "prior.module"
            module.write_bytes(doc)
            prefix = "" if version == 1 else "namespace Use;import Old;public "
            client = source(folder, "Use", prefix + "int main(int n){var x=int[]();return Keep(n);}")
            linked = folder / "prior-linked.json"
            linked.write_bytes(compile_give("link", module, digest, client))
            call(linked, [("Use.main", ["13"], "13", None)], scalar=True)
            client = source(folder, "LiveUse", prefix + "int main(int n){var x=Append(int[](),Keep(n));return x[0];}")
            linked.write_bytes(compile_give("link", module, digest, client))
            call(linked, [("Use.main", ["-7"], "-7", None)], scalar=True)
            rejected("dotnet", LIBRARY, "link", "--legacy-text", module, digest, client)
    for name, text, version, digest in (
        ("Identity", "int main(int n){return n;}", 1,
         "f4be6209dda86592b4e24bf3a21ce0f48c31c863f32539d12082c17274179300"),
        ("Index", "int main(int n){return n;} int Spare(bytes b){return b[0];}", 4,
         "c19fd62f950f76b5cae7ada1e11f9e14b616f6cfee70040309529d5cef5833ec"),
        ("Generic", "namespace App;private T Pass<T>(T x){return x;}public int main(int n){return Pass<int>(n);}", 20,
         "bee87527b4169352104994fe0de74a1f95017f851d03e7ebd289d6b320165abd")):
        app = source(folder, name, text, [{"input": "7", "value": "7"}])
        check(bundle(folder, app, version)[0] == digest, name)
    compile_give("pack", "Flat", source(folder, "Raw", "int CountIt(int[] x){return Count(x);}"),
                 reject="scoped module")
    for declaration in ("int[] Create(){return int[]();}", "int Size(int[] xs){return Count(xs);}",
                        "record Exposed{int[] values;}"):
        for access in ("public", "internal"):
            src = source(folder, "Unsealed", "namespace Raw;" + access + " " + declaration +
                         "public int Other(){return 1;}")
            if access == "public" and declaration.startswith("record "):
                # This public wrapper carries an explicitly typed field. Raw
                # ports and internal wrappers still need independent refusals.
                wrapper = json.loads(compile_give("pack", "Raw", src))
                check(wrapper["schema"] == "give.module.v45" and
                      wrapper["types"][0]["fields"] == [{"name": "values", "type": "int[]"}],
                      wrapper)
            else:
                compile_give("pack", "Raw", src, reject="GV4011")
    # Version dispatch must precede even failing build-time initializers.
    for text, wrong in (
        ("namespace Raw;public record Buffer<T>{T[] data;}", [4, 11, 12, 14]),
        ("namespace Raw;private const int Fail=1/0;public int Live(){var x=int[]();return Fail;}", [4, 11, 12, 13]),
        ("namespace Raw;private const int Fail=1/0;public int Live(){return Fail;}", [13, 14])):
        for version in wrong:
            bad_module(folder, json.dumps({"schema": "give.module.v" + str(version), "name": "Raw",
                                          "sources": [text]}).encode(), idle, "schema does not match")
    for declaration in ("private int Size(int[] xs){return 3;}", "private record R{int [ ] item;}",
                        "private int Ignore(){var x=int [/**/] ();return 2;}"):
        app = source(folder, "Original", "namespace Original;" + declaration + "public int main(){return 3;}")
        compile_give("project-bundle-schema", "--rebuild-original", app, reject="give.bundle.v21")
    for marker, initializer in (("--no-array-source", "var x=int[]();"), ("--array-source", "")):
        app = source(folder, "Disguised", "namespace D;private const int Fail=1/0;public int main(){" +
                     initializer + "return Fail;}")
        compile_give("project-bundle-schema", marker, app, reject="give.bundle.v21")
    print("PASS seven prior pins, legacy readers, raw ports, schema dispatch and linked array consumers")


TEMPLATES = """namespace Storage;
public record Series<T> { T[] values; }
public Series<T> Start<T>() { return Series<T>(T[]()); }
public Series<T> Push<T>(Series<T> xs,T value) { return Series<T>(Append(xs.values,value)); }
public T Read<T>(Series<T> xs,int n,T fallback) {
    return if(n<0){fallback}else{if(n<Count(xs.values)){xs.values[n]}else{fallback}};
}
public Series<T> Change<T>(Series<T> xs,int n,T value) {
    return Series<T>(ReplaceAt(xs.values,n,value));
}"""
CLIENT = """namespace Use;import Storage;
private const Series<int> Saved=Push<int>(Start<int>(),7);
public int Main(int i){return Read<int>(Push<int>(Saved,8),i,-1);}
public int Both(int i){
    var changed=Change<int>(Saved,i,9);
    return Read<int>(Saved,0,0)*10+Read<int>(changed,0,0);
}"""


def packaged(folder, name, library, client, version, rows, *, entries=15, prior=None):
    module = folder / (name + ".module")
    rejected("dotnet", LIBRARY, "project-check", "--legacy-text", "--pack", name, *library)
    data = compile_give("pack", name, *library)
    module.write_bytes(data)
    schema = "give.module.v" + str(version)
    check(json.loads(data)["schema"] == schema, data[:100])
    check(compile_give("pack", name, *reversed(library)) == data, "file order changed module")
    package = compile_give("package", "--module", module, pin(data), client)
    roots = [arg for entry in sorted({case[0] for case in rows}) for arg in ("--entry", entry)]
    check(compile_give("package", *roots, client, *library) == package, "source and pinned packages differ")
    check(json.loads(package)["schema"] == f"give.entries.v{entries}", package[:100])
    target = folder / (name + ".json")
    target.write_bytes(package)
    call(target, rows)
    def link(program, cases):
        linked = folder / (name + ".scalar")
        linked.write_bytes(compile_give("link", module, pin(data), program))
        call(linked, cases, scalar=True)
        compile_give("link", module, "0" * 64, program, reject="pin")

    if version == 13:
        # These two service clients each have two entries but no lowercase
        # main. Export each operation in turn and replay the package oracle.
        compile_give("link", module, pin(data), client, reject="Expected a pure public main")
        for route in sorted({case[0] for case in rows}):
            namespace, function = route.rsplit(".", 1)
            wrapper = f"public int main(int n){{return {function}(n);}}"
            program = source(folder, namespace + function, client.read_text(encoding="utf-8") + wrapper)
            link(program, [(namespace + ".main", *case[1:]) for case in rows if case[0] == route])
    else:
        link(client, rows)
    rejected("dotnet", LIBRARY, "package", "--legacy-text", "--module", module, pin(data), client)
    compile_give("package", "--module", module, "0" * 64, client, reject="pin")
    if prior is not None:
        # Keep the signed v14 source pin and the original concrete column
        # layout. The rebuilt package uses the Give computation schema.
        older = data.replace(schema.encode(), b"give.module.v14")
        check(pin(older) == prior[0], "v14 source bytes changed")
        archived = folder / (name + ".old.module")
        archived.write_bytes(older)
        previous = compile_give("package", "--module", archived, prior[0], client)
        check(pin(previous) == prior[1], "v14 package bytes changed")
        target.write_bytes(previous)
        call(target, rows)
    for wrong in {4, 11, 12, 13, 14} - {version, 14 if prior else version}:
        bad_module(folder, data.replace(schema.encode(), ("give.module.v" + str(wrong)).encode()),
                   client, "schema does not match")
    bad_module(folder, data + b" ", client, "metadata")
    bad_module(folder, data.replace(b'"exports":', b'"redirected":'), client, "metadata")
    return json.loads(data)


def modules(folder):
    dormant = source(folder, "Dormant", "namespace Dormant;private int Ignore(){var a=int[]();return 0;}"
                     "public int Same(int n){return n;}")
    rejected("dotnet", LIBRARY, "project-check", "--legacy-text", "--pack", "Dormant", dormant)
    rejected("dotnet", LIBRARY, "package", "--legacy-text", dormant)
    library = source(folder, "Storage", TEMPLATES)
    client = source(folder, "Use", CLIENT)
    cases = [("Use.Main", [str(i)], str({0: 7, 1: 8}.get(i, -1)), None)
             for i in (-2147483648, -1, 0, 1, 2, 2147483647)]
    cases += [("Use.Both", ["0"], "79", None), ("Use.Both", ["1"], None, "Bounds")]
    doc = packaged(folder, "Storage", [library], client, 13, cases)
    check(doc["types"][0]["fields"] == [{"name": "values", "type": "T[]"}], doc["types"])
    check([e["name"] for e in doc["exports"]] == ["Start", "Push", "Read", "Change"], doc["exports"])
    # The open v13 pin knows nothing about the eventual private row. The
    # consuming namespace owns its layout for both ways of importing Storage.
    buyer = source(folder, "Rows", """namespace Rows;import Storage;
private record Row{int hidden;int key;}
public int Size(int n){var rows=Push<Row>(Start<Row>(),Row(1/n,7));return Count(rows.values);}
public int Last(int n){
    var rows=Push<Row>(Start<Row>(),Row(1/n,7));
    return Read<Row>(rows,0,Row(0,0)).key;
}""")
    packaged(folder, "Storage", [library], buyer, 13,
             [("Rows.Size", ["0"], "1", None), ("Rows.Last", ["0"], "7", None)], entries=17)
    mixed = source(folder, "Mixed", TEMPLATES + "private int Extra(){return 1;}")
    helpers = json.loads(compile_give("pack", "Storage", mixed))
    check(helpers["schema"] == "give.module.v49" and helpers["profile"] == "give.module.v13" and
          helpers["features"] == ["privateTemplates", "scalarHelpers"] and
          helpers["exports"] == doc["exports"], helpers)
    for access in ("public", "internal"):
        mixed = source(folder, "Mixed", TEMPLATES + access + " int Extra(){return 1;}")
        compile_give("pack", "Storage", mixed, reject="GV2085")

    hidden = source(folder, "HiddenArrays", """namespace Closed;
private int Last(int n){var xs=Append(int[](),n);return xs[^1];}""")
    visible = source(folder, "Closed", "namespace Closed;public int Forward(int n){return Last(n);}")
    consumer = source(folder, "Client", "namespace Client;import Closed;public int main(int n){return Forward(n);}")
    doc = packaged(folder, "Closed", [visible, hidden], consumer, 14, [("Client.main", ["23"], "23", None)])
    check([e["name"] for e in doc["exports"]] == ["Forward"], doc)
    private = source(folder, "Store", TEMPLATES.replace("Storage", "Store").replace("public", "private") + """
private record Amount { int cents; requires Valid; }
private bool Valid(int cents){return cents>0;}
public int Price(int n){
    var rows=Push<Amount>(Start<Amount>(),Amount(n));
    return Read<Amount>(rows,0,Amount(1)).cents;
}""")
    cost = source(folder, "Cost", "namespace Cost;import Store;public int main(int n){return Price(n);}")
    packaged(folder, "Store", [private], cost, 21,
             [("Cost.main", ["4"], "4", None), ("Cost.main", ["0"], None, "Contract")],
             entries=17, prior=("ada4606b1af9596c2d0aa8badac7f69f9d807de09da9a2e3044036ad906304b3",
                                "0f43ef30b3cdd52c1463168ea869db4fe384ff36b383d75d1af1d99f4411f779"))
    latent = source(folder, "Latent", """namespace Latent;
private int Ignore(){var xs=int[]();return Count(xs);}
public int Keep(int n){return n;}""")
    dormant = compile_give("pack", "Latent", latent)
    check(json.loads(dormant)["schema"] == "give.module.v14", "lost dormant source requirement")
    user = source(folder, "User", "namespace User;import Latent;public int main(int n){return Keep(n);}")
    sealed = folder / "latent.module"
    sealed.write_bytes(dormant)
    check(json.loads(compile_give("package", "--module", sealed, pin(dormant), user))["schema"]
          != "give.entries.v15", "dormant operation leaked into model")
    for text in ("int main(int[] xs){return Count(xs);}", "int[] main(){return int[]();}"):
        compile_give("project-plan", source(folder, "RawPort", text), reject="GV4011")
    exported = source(folder, "Escapes", """namespace Escapes;
private record Wrap{int[] data;}
public Wrap Make(){return Wrap(int[]());}""")
    compile_give("pack", "Escapes", exported, reject="GV4011")
    print("PASS v13 templates, archived v14 and current v21 scoped storage, package and scalar parity")


def bundles(folder):
    for label, body in (
            ("Dormant", "private int Unused(){var x=int[]();return Count(x);}"),
            ("Mixed", "private record Sequence<T>{T[] items;}")):
        app = source(folder, label, "namespace App;" + body + "public int main(int n){return n;}",
                     [{"input": "7", "value": "7"}])
        check(bundle(folder, app, 21)[1]["schema"] == "give.scalar.v1", "Dormant operation leaked")
        for flag in ("--legacy-text", "--rebuild-original"):
            rejected("dotnet", LIBRARY, "project-plan", flag, app)
            rejected(sys.executable, PREVIEW, "bundle", flag, app, folder / "refused.zip")
            check(not (folder / "refused.zip").exists(), "Published unsupported source")
    live = source(folder, "Live", "int main(int n){var xs=Append(int [ ] (),n);return xs[^1];}",
                  [{"input": "41", "value": "41"}])
    check(bundle(folder, live, 21)[1]["schema"] == "give.scalar.v17", "Live column needs v17")
    print("PASS v21 bundles, live scalar columns and dormant source-only requirements")


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        root = Path(directory)
        guards(root)
        modules(root)
        bundles(root)
