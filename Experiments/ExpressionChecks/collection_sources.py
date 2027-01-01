# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Source identity for generic collection helpers, including dormant code."""

import json
from pathlib import Path
from tempfile import TemporaryDirectory

from arrays import bundle, compile_give, pin
from dependency_modules import client, exercise, flags, project, refuse, save
from indexing import ROOT, check, source
from list_sources import reissue, version
from record_transforms import reissue as reissue_bundle, row

LABELS = (ROOT / "Experiments/CollectionContracts/LabelBatch.gv").read_text(encoding="utf-8")
LAST = ("T Last<T>(T[] xs,T seed,int take){var r=seed;"
        "foreach(T x in xs){if(take>0){r=x;}}return r;}")
CALL = "Last<int>(Append(int[](),n),7,n)"


def modules(folder):
    owner = source(folder, "Labels", LABELS)
    data = compile_give("pack", "Labels", owner)
    version(data, 29)
    check(pin(data) == "3fc7a36104da89f09fa0966e4bfc184735378fd80d932325ee910f8d3bb109a7", "label pin")
    labels = save(folder / "Labels.module", data)
    batch = "FromColumns<int>(Append(int[](),7),Append(int[](),n))"
    app = client(folder, "Price", ["Labels"], f"Latest<int>({batch},7,0).value")
    exercise(folder, app, [owner], labels, [], lambda n: n)
    compile_give("link", "--legacy-text", labels.path, labels.pin, app, reject="GV2126")
    for wrong in (13, 15, 23, 25, 27):
        other = reissue(folder, data, 29, wrong)
        compile_give("package", *flags(other), app, reject="GV2126")

    # The actual dependency is sealed. The source file using a pinned
    # collection does not inherit that collection's syntax requirements.
    helper = project(folder, "Review", ["Labels"],
                     f"public int Read(int n){{return Latest<int>({batch},7,0).value;}}")
    outer = client(folder, "Display", ["Review"], "Read(n)")
    plain = compile_give("pack", *flags(labels), "Review", helper)
    version(plain, 22)
    exercise(folder, outer, [owner, helper], save(folder / "Plain.module", plain), [labels], lambda n: n)
    compile_give("package", *flags(labels, reissue(folder, plain, 22, 30)), outer, reject="GV2126")

    # A new loop in a peer file selects v30 for the whole namespace.
    peer = project(folder, "Review", [], "private " + LAST, label="Peer")
    body = project(folder, "Review", ["Labels"],
                   f"public int Read(int n){{return {CALL};}}", label="Body")
    code = compile_give("pack", *flags(labels), "Review", peer, body)
    version(code, 30)
    check(code == compile_give("pack", *flags(labels), "Review", body, peer), "file order")
    check(json.loads(code)["dependencies"] == [labels.record], "direct pins")
    wrapped = save(folder / "Review.module", code)
    exercise(folder, outer, [owner, peer, body], wrapped, [labels], lambda n: n if n > 0 else 7)
    for wrong in (22, 24, 26, 28):
        compile_give("package", *flags(labels, reissue(folder, code, 30, wrong)), outer, reject="GV2126")
    compile_give("package", "--legacy-text", *flags(labels, wrapped), outer, reject="GV2126")
    changed = source(folder, "NewLabels", LABELS.replace("namespace Labels;", "namespace Labels;\n"))
    edited = save(folder / "Edited.module", compile_give("pack", "Labels", changed))
    check(edited.pin != labels.pin, "edited label pin")
    refuse("package", *flags(edited, wrapped), outer)
    refuse("link", *flags(edited), wrapped.path, wrapped.pin, outer)
    print("PASS v29/v30 collection modules, source and pin parity, reordered peers and stale dependencies")


def archive(folder, app):
    original = compile_give("project-plan", app)
    check(compile_give("project-bundle-schema", "--collection-source", app).strip()
          == b"give.bundle.v31", app)
    for flag in ("--record-transform-source", "--projection-source"):
        compile_give("project-bundle-schema", flag, app, reject="give.bundle.v31")
    _, plan = bundle(folder, app, 31)
    check(json.loads(original) == plan, "archive changed the executable")
    for wrong in (28, 29, 30):
        reissue_bundle(folder, app, f"give.bundle.v{wrong}")
    return plan


def bundles(folder):
    values = (-1, 0, 3)
    calls = [{"input": str(n), "value": str(n if n > 0 else 7)} for n in values]
    main = "int main(int n){return " + CALL + ";}"
    archive(folder, source(folder, "Select", LAST + main, calls))

    # Keep storage and the entry in one file to exercise bundle replay,
    # including the difference between a stored zero and a missing match.
    owner = LABELS.replace("public ", "private ") + """
public int main(int n) {
    var batch = FromColumns<int>(Append(int[](), 7), Append(int[](), 0));
    var match = Latest<int>(batch, n, 0);
    return if (match.found) { match.value } else { -1 };
}
"""
    cases = [{"input": str(n), "value": "0" if n == 7 else "-1"} for n in (7, 0, -22)]
    archive(folder, source(folder, "Label", owner, cases))

    # A field or a signature alone must be checked even if its template
    # is dormant and the rebuilt executable would be byte-identical.
    identity = "int main(int n){return n;}"
    same = [{"input": str(n), "value": str(n)} for n in values]
    prior = source(folder, "Prior", "record Box<T>{T value;}" + identity, same)
    compile_give("project-bundle-schema", "--collection-source", prior, reject="give.bundle.v31")
    _, old = bundle(folder, prior, 20)
    reissue_bundle(folder, prior, "give.bundle.v31")
    features = ("record Box<T>{private T value;}", "record Box<T>{bool found;T value;}",
                "record Box<T>{int key;T value;}", "record Box<T>{int[] keys;T value;}",
                "int[] Keep<T>(int[] keys,T x){return keys;}")
    for i, declaration in enumerate(features):
        app = source(folder, f"Dormant{i}", declaration + identity, same)
        check(compile_give("project-bundle-schema", app).strip() == b"give.bundle.v31", declaration)
        check(json.loads(compile_give("project-plan", app)) == old, "dormant declaration changed identity")
        if i == 0:
            archive(folder, app)

    # A record boundary and earlier syntax inside a collection still need
    # their normal binding and validation when the enclosing bundle is v31.
    steps = "".join(f"var n{i}={'x' if not i else 'n' + str(i-1)}+1;" for i in range(140))
    program = ("record Row{int n;}int Add(int x){" + steps + "return n139;}"
               "Row main(Row r){return Row(Add(r.n));}")
    base = source(folder, "Base", program)
    before = json.loads(compile_give("project-plan", base))
    cases = [{"input": json.dumps(row("Row", n="2")), "value": row("Row", n="142")},
             {"input": json.dumps(row("Row", n="2147483647")), "failure": "Overflow"}]
    model = archive(folder, source(folder, "Retained", LAST + program, cases))
    check(model == before and model["schema"] == "give.transform.v2", "retained boundary")
    print("PASS v31 guarded, private, fixed, dormant, retained and reissued source bundles")


def generic_statements(folder):
    choose = """T Choose<T>(T value, int n, T fallback) {
    var found = fallback;
    for (var i = 0; i < n; i++) {
        if (i == 0) { continue; }
        found = value;
        break;
    }
    return found;
}"""
    seed = project(folder, "BaseCosts", [], "public int First(int n){return n+7;}")
    base = save(folder / "base.module", compile_give("pack", "BaseCosts", seed))
    convert = project(folder, "Costs", ["BaseCosts"], "private " + choose +
                      " public int Price(int n){return Choose<int>(First(n),n,5);}")
    customer = client(folder, "Orders", ["Costs"], "Price(n)")
    encoded = compile_give("pack", *flags(base), "Costs", convert)
    header = json.loads(encoded)
    check(header["schema"] == "give.module.v49" and header["profile"] == "give.module.v30" and
          header["features"] == ["genericStatements"] and header["dependencies"] == [base.record], header)
    packed = save(folder / "costs.module", encoded)
    exercise(folder, customer, [seed, convert], packed, [base], lambda n: n+7 if n > 1 else 5)
    compile_give("package", "--legacy-text", *flags(base, packed), customer, reject="GV2133")
    for replacement in (b"[]", b'["genericStatements","genericStatements"]', b'["unknown"]'):
        altered = save(folder / "bad.module", encoded.replace(b'["genericStatements"]', replacement))
        compile_give("package", *flags(base, altered), customer, reject="GV2133")
    prior = encoded.replace(b'"give.module.v49","profile":"give.module.v30","features":["genericStatements"]',
                            b'"give.module.v30"')
    altered = save(folder / "old.module", prior)
    compile_give("package", *flags(base, altered), customer, reject="GV2133")
    check(prior != encoded, "missing feature profile")

    calls = [{"input": str(n), "value": str(n + 7 if n > 1 else 5)} for n in (-1, 0, 1, 2, 12)]
    app = source(folder, "CostFlow", choose + " int main(int n){return Choose<int>(n+7,n,5);}", calls)
    bundle(folder, app, 34)
    for old in (29, 30, 31, 32, 33):
        reissue_bundle(folder, app, f"give.bundle.v{old}")
    identity = "int main(int n){return n;}"
    dormant = source(folder, "DormantFlow", choose + identity)
    previous = source(folder, "EarlierFlow", identity)
    check(compile_give("project-plan", dormant) == compile_give("project-plan", previous), "dormant flow plan")
    check(compile_give("project-bundle-schema", dormant).strip() == b"give.bundle.v34", "dormant flow profile")
    compile_give("project-bundle-schema", "--generic-statements-source", previous, reject="give.bundle.v34")
    print("PASS v49 generic statements, direct dependency, legacy refusal, v34 bundles and dormant code")


def counted_start(folder):
    code = "int Total(int n){var a=0;for(var i=n;i<5;i++){a=a+i;}return a;}"
    numeric = lambda n: sum(range(n, 5))
    costs = project(folder, "Window", [], "public " + code)
    customer = client(folder, "Ranges", ["Window"], "Total(n)")
    encoded = compile_give("pack", "Window", costs)
    header = json.loads(encoded)
    check(header["schema"] == "give.module.v49" and header["features"] == ["countedStart"], header)
    library = save(folder / "start.module", encoded)
    retained, scalar = exercise(folder, customer, [costs], library, [], numeric)
    check(json.loads(retained)["schema"] == "give.entries.v20", retained[:100])
    check(json.loads(scalar)["schema"] == "give.scalar.v20", scalar[:100])
    cases = [{"input": str(n), "value": str(numeric(n))} for n in (-7, -1, 2, 5, 2147483647)]
    app = source(folder, "Hours", code + "int main(int n){return Total(n);}", cases)
    bundle(folder, app, 35)
    reissue_bundle(folder, app, "give.bundle.v34")
    identity = "int main(int n){return n;}"
    dormant = source(folder, "DormantStart", code + identity)
    previous = source(folder, "OldStart", identity)
    check(compile_give("project-plan", dormant) == compile_give("project-plan", previous), "dormant range plan")
    check(compile_give("project-bundle-schema", dormant).strip() == b"give.bundle.v35", "dormant range")
    compile_give("project-bundle-schema", "--counted-start-source", previous, reject="give.bundle.v35")
    compile_give("project-bundle-schema", "--generic-statements-source", dormant, reject="give.bundle.v35")
    print("PASS counted starts in scalar, package, module, bundle and dormant code")


def alternatives(folder):
    demo = ROOT / "Experiments/NumericHost/examples/CapacityStatus.gv"
    body = demo.read_text().split("namespace Workshop;", 1)[1]
    cases = json.loads(Path(str(demo) + ".tests.json").read_bytes())["cases"]
    app = source(folder, "Capacity", "namespace Workshop;" + body, cases)
    bundle(folder, app, 36)
    reissue_bundle(folder, app, "give.bundle.v35")
    simple = source(folder, "Simple", "int main(int n){return n;}", [{"input": "1", "value": "1"}])
    compile_give("project-bundle-schema", "--union-source", simple, reject="give.bundle.v36")
    compile_give("project-bundle-schema", "--counted-start-source", app, reject="give.bundle.v36")

    # Even an unused union changes the source profile. The retained and
    # scalar plans still describe only the selected calculation.
    dormant = source(folder, "Dormant", "union Choice { Left(); Right(); } int main(int n){return n;}")
    check(compile_give("project-bundle-schema", dormant).strip() == b"give.bundle.v36", "dormant union")
    check(compile_give("project-plan", dormant) == compile_give("project-plan", simple), "identity plan")
    library = project(folder, "Workshop", [], body.replace("int main(", "int Seconds("))
    data = compile_give("pack", "Workshop", library)
    header = json.loads(data)
    check(header["schema"] == "give.module.v49" and header["features"] == ["closedUnions"], header)
    module = save(folder / "workshop.module", data)
    customer = client(folder, "StatusClient", ["Workshop"], "Seconds(n)")
    exercise(folder, customer, [library], module, [], lambda n: -1 if n < 0 else 180 if not n else 120 // n)
    print("PASS union source profiles, dormant syntax, checked and linked status")


def cursor_loops(folder):
    code = "int Steps(int n){var i=0;while(i<n && i<8){i+=2;}return i;}"
    def distance(n):
        return 2 * ((min(8, max(0, n)) + 1) // 2)
    cases = [{"input": str(n), "value": str(distance(n))} for n in (-7, 0, 1, 2, 7, 9, 2147483647)]
    app = source(folder, "Stride", code + "int main(int n){return Steps(n);}", cases)
    bundle(folder, app, 37)
    reissue_bundle(folder, app, "give.bundle.v36")
    compile_give("project-bundle-schema", "--union-source", app, reject="give.bundle.v37")
    identity = "int main(int n){return n;}"
    dormant = source(folder, "DormantCursor", code + identity)
    previous = source(folder, "OldCursor", identity)
    check(compile_give("project-bundle-schema", dormant).strip() == b"give.bundle.v37", "dormant cursor")
    check(compile_give("project-plan", dormant) == compile_give("project-plan", previous), "cursor plan")
    compile_give("project-bundle-schema", "--cursor-source", previous, reject="give.bundle.v37")

    client_app = client(folder, "StrideClient", ["Walk"], "Steps(n)")
    for suffix, more, features in [
        ("Simple", "", ["cursorLoops"]),
        ("Together", "private union Flag { Yes(); No(); }"
                     "private T Pick<T>(T x,int n){var r=x;for(var i=1;i<n;i++){r=x;}return r;}",
         ["genericStatements", "countedStart", "closedUnions", "cursorLoops"])
    ]:
        library = project(folder, "Walk", [], more + "public " + code, label="Walk" + suffix)
        data = compile_give("pack", "Walk", library)
        header = json.loads(data)
        check(header["schema"] == "give.module.v49" and header["features"] == features, header)
        module = save(folder / ("walk" + suffix + ".module"), data)
        retained, scalar = exercise(folder, client_app, [library], module, [], distance)
        check(json.loads(retained)["schema"] == "give.entries.v20", retained[:100])
        check(json.loads(scalar)["schema"] == "give.scalar.v20", scalar[:100])
        altered = save(folder / "no-cursor.module", data.replace(b'"cursorLoops"', b'"countedStart"'))
        compile_give("package", *flags(altered), client_app, reject="GV2133")
    print("PASS cursor loops, v37 bundles, v49 independent and combined features, reissued modules")


def private_collections(folder):
    # An array of records can store arrays. The declaration alone can
    # already contain arrays in older versions. Only the outer storage
    # operation changes which compiler can read the source.
    bag = "private record Bag { int[] items; }"
    body = ("var tags=Append(int[](),n);var row=Bag(tags);"
            "var stacks=Append(Bag[](),row);return stacks[0].items[0];")
    cases = [{"input": str(x), "value": str(x)} for x in (-2147483648, 0, 47, 2147483647)]
    app = source(folder, "Rows", "namespace Rows;" + bag + "public int main(int n){" + body + "}", cases)
    bundle(folder, app, 38)
    reissue_bundle(folder, app, "give.bundle.v37")
    compile_give("project-bundle-schema", "--cursor-source", app, reject="give.bundle.v38")
    dormant = source(folder, "DormantRows", "namespace DormantRows;" + bag + "private int Store(int n){" + body +
                     "}public int main(int n){return n;}")
    previous = source(folder, "Separate", "namespace Separate;" + bag + "public int main(int n){return Bag(Append(int[](),n)).items[0];}")
    check(compile_give("project-bundle-schema", dormant).strip() == b"give.bundle.v38", "dormant private rows")
    check(compile_give("project-bundle-schema", previous).strip() != b"give.bundle.v38", "no enclosing array")
    compile_give("project-bundle-schema", "--private-collection-source", previous, reject="give.bundle.v38")

    library = project(folder, "Warehouse", [], bag + "public int Load(int n){" + body + "}")
    data = compile_give("pack", "Warehouse", library)
    spec = json.loads(data)
    check(spec["schema"] == "give.module.v49" and spec["features"] == ["privateCollections"], spec)
    module = save(folder / "bags.module", data)
    customer = client(folder, "Store", ["Warehouse"], "Load(n)")
    exercise(folder, customer, [library], module, [], lambda n: n)
    altered = save(folder / "bags-forged.module", data.replace(b'"privateCollections"', b'"cursorLoops"'))
    compile_give("package", *flags(altered), customer, reject="GV2133")
    print("PASS private variable-length rows, v38 bundles, standalone and pinned scalar calls")

    # An open row may carry its own array. Even an uncalled signature
    # must be checked in the template owner's declaration scope.
    bag_type = "record Bag<T>{T[] values;}"
    identity = "Bag<T>[] Keep<T>(Bag<T>[] rows){return rows;}"
    generic = "private " + bag_type + "private " + identity
    standalone = source(folder, "OpenRows", "namespace OpenRows;" + generic +
                        "public int main(int n){return n;}", cases)
    bundle(folder, standalone, 38)
    reissue_bundle(folder, standalone, "give.bundle.v37")
    template = project(folder, "Open", [], "public " + bag_type + "public " + identity)
    data = compile_give("pack", "Open", template)
    check(json.loads(data)["features"] == ["privateCollections"], "open storage evidence")
    pin = save(folder / "open.module", data)
    plain = project(folder, "PlainImport", ["Open"], "public int Identity(int n){return n;}")
    version(compile_give("pack", *flags(pin), "PlainImport", plain), 22)
    consumer = client(folder, "Reader", ["Open"],
                      "Keep(Append(Bag<int>[](), Bag<int>(Append(int[](),n))))[0].values[0]")
    exercise(folder, consumer, [template], pin, [], lambda n: n)
    old = data.replace(b'"schema":"give.module.v49","profile":', b'"schema":').replace(
        b'"features":["privateCollections"],', b'')
    check(json.loads(old)["schema"] == "give.module.v33", "historical shape")
    compile_give("package", *flags(save(folder / "open-old.module", old)), consumer, reject="GV2133")
    print("PASS open arrays of variable-length rows, v38 bundles, dormant declarations and pin isolation")


def tail_calls(folder):
    # Bound the incoming argument here only to keep the public CLI run
    # short even on int.MaxValue. The recursion itself needs no hint.
    body = ("int Accumulate(int left,int total){if(left<=0){return total;}"
            "return Accumulate(left-1,total+left);}")
    calc = "int Total(int n){return Accumulate(n%37,7);}"

    def total(n):
        count = max(0, n) % 37
        return 7 + count * (count + 1) // 2

    cases = [{"input": str(n), "value": str(total(n))} for n in (-7, 0, 1, 2, 6, 40, 2147483647)]
    app = source(folder, "Shelf", body + calc + "int main(int n){return Total(n);}", cases)
    bundle(folder, app, 39)
    reissue_bundle(folder, app, "give.bundle.v38")
    compile_give("project-bundle-schema", "--private-collection-source", app, reject="give.bundle.v39")
    identity = "int main(int n){return n;}"
    dormant = source(folder, "DormantCount", body + identity)
    original = source(folder, "SeparateCount", identity)
    check(compile_give("project-bundle-schema", dormant).strip() == b"give.bundle.v39", "dormant tail call")
    check(compile_give("project-plan", dormant) == compile_give("project-plan", original), "identity plan")
    compile_give("project-bundle-schema", "--tail-call-source", original, reject="give.bundle.v39")

    library = project(folder, "ShelfCost", [], "private " + body + "public " + calc)
    data = compile_give("pack", "ShelfCost", library)
    spec = json.loads(data)
    check(spec["schema"] == "give.module.v49" and spec["features"] == ["boundedTailCalls"], spec)
    module = save(folder / "shelf.module", data)
    customer = client(folder, "Purchaser", ["ShelfCost"], "Total(n)")
    exercise(folder, customer, [library], module, [], total)
    altered = save(folder / "shelf-changed.module", data.replace(b'"boundedTailCalls"', b'"cursorLoops"'))
    compile_give("package", *flags(altered), customer, reject="GV2133")
    print("PASS bounded tail calls, v39 bundles, dormant declarations, retained and linked module checks")


if __name__ == "__main__":
    with TemporaryDirectory() as tmp:
        modules(Path(tmp))
        bundles(Path(tmp))
        generic_statements(Path(tmp))
        counted_start(Path(tmp))
        alternatives(Path(tmp))
        cursor_loops(Path(tmp))
        private_collections(Path(tmp))
        tail_calls(Path(tmp))
