# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run python3 -B Experiments/ExpressionChecks/dependency_modules.py from the repo root.

Build Library and RequestHost in Release first. Exercise the same CLI commands
as give without rebuilding at each invocation. Inputs are disposable v3 projects.
"""
import json
from dataclasses import dataclass, replace
from hashlib import sha256
from pathlib import Path
from tempfile import TemporaryDirectory

from indexing import LIBRARY, ROOT, check, run, source
from primitives import call, rejected


def cli(*args):
    return run("dotnet", LIBRARY, *args)


def refuse(*args):
    rejected("dotnet", LIBRARY, *args)


@dataclass(frozen=True)
class Module:
    name: str
    path: Path
    pin: str

    @property
    def record(self):
        return {"name": self.name, "sha256": self.pin}


def flags(*modules):
    return [field for module in modules for field in ("--module", module.path, module.pin)]


def save(path, data):
    path.write_bytes(data)
    return Module(json.loads(data)["name"], path, sha256(data).hexdigest())


def change_dependencies(folder, module, label, records):
    # Edit just the dependency list. Re-serializing the whole module would
    # change the compiler's source escaping and mask metadata validation.
    data = module.path.read_bytes()
    old = json.loads(data)["dependencies"]

    def encode(items):
        return json.dumps(items, separators=(",", ":")).encode()

    check(data.count(encode(old)) == 1, "noncanonical dependency array")
    return save(folder / (label + ".json"), data.replace(encode(old), encode(records)))


def pack(folder, name, units, direct=(), indirect=(), *, label=None):
    data = cli("pack", *flags(*direct, *indirect), name, *units)
    doc = json.loads(data)
    check(doc["name"] == name, doc)
    if direct:
        expected = [m.record for m in sorted(direct, key=lambda m: m.name)]
        check(doc["schema"] == "give.module.v22" and doc["dependencies"] == expected, doc)
        check(sorted(doc["sources"]) == sorted(file.read_bytes().decode("utf-8") for file in units),
              "dependency source leaked into " + name)
    else:
        check("dependencies" not in doc, doc)
    return save(folder / ((label or name) + ".module.json"), data)


def project(folder, name, imports, body, *, label=None):
    return source(folder, label or name, f"namespace {name};" +
                  "".join(f"import {item};" for item in imports) + body)


def client(folder, label, imports, expr, local=""):
    return project(folder, "Client", imports, local + "public int main(int n){return " + expr + ";}", label=label)


def execute(folder, data, scalar, expected):
    path = folder / ("linked.json" if scalar else "retained.json")
    path.write_bytes(data)
    rows = []
    for n in (-7, 0, 6, 2147483647):
        value = expected(n)
        outcome = (str(value), None) if -(1 << 31) <= value < 1 << 31 else (None, "Overflow")
        rows.append(("Client.main", [str(n)], *outcome))
    call(path, rows, scalar=scalar)


def exercise(folder, app, sources, root, deps, expected):
    direct = cli("package", "--entry", "Client.main", app, *sources)
    args = [*flags(root, *deps), "--entry", "Client.main", app]
    retained = cli("package", *args)
    check(retained == direct == cli("package", "--entry", "Client.main", *flags(*reversed(deps), root), app),
          ("retained order or source mismatch", app))
    linked = cli("link", *flags(*deps), root.path, root.pin, app)
    if len(deps) > 1:
        check(linked == cli("link", *flags(*reversed(deps)), root.path, root.pin, app), ("link order", app))
    execute(folder, retained, False, expected)
    execute(folder, linked, True, expected)
    return retained, linked


LEAF = "Give.Characters"
TEXT = "Give.Text"
SHIFT = "private int Adjust(int x){return x+3;}public int Shift(int x){return Adjust(x);}"
LINE = "private int Adjust(int x){return Shift(x)*2;}public int Line(int x){return Adjust(x)+Shift(x);}"


def prior(folder):
    # Preserve the original module pins. Check linked and retained executables
    # in the Give schema using the exact bytes written to stdout.
    modules = {}
    for name, code, version, digest in [
        ("Flat", "int Keep(int n){return n;}", 1,
         "ed1567bae63bc1c38adb52b1d558773d4fbb5050f4de6eb0e379094d50232f90"),
        ("Old", "namespace Old;public int Keep(int n){return n;}", 4,
         "fd4757410003e971ee1ca9c7f30b4446415ce216ddf2bbf364e3dca4b65449a8"),
        ("Typed", "namespace Typed;public int Change(int n){int x=n;return x+2;}", 20,
         "c2ddb554bbfde71d7ae67037da91c83b867ac4dc8359c6ab9e3c60bf505fbac1"),
        ("Give.Extra", "namespace Give.Extra;public int Inc(int n){int x=n;x++;return x;}", 21,
         "8f41816bae83829ccd36f8fe6fe0dd925bd80a2fea338fab7f8d816683988108"),
    ]:
        module = modules[name] = pack(folder, name, [source(folder, name, code)])
        check(module.pin == digest and json.loads(module.path.read_bytes())["schema"] == f"give.module.v{version}",
              ("changed historical module", name, module.pin))
    leaf_src = project(folder, LEAF, [], SHIFT)
    leaf = pack(folder, LEAF, [leaf_src])
    check(leaf.pin == "3cfe54a67aa5cb158763c6b78359da67fe0f039e6c47b2624ff9402ea047624e", leaf)
    app = client(folder, "Direct", [LEAF], "Shift(n)")
    for scalar, data, digest in [
        (True, cli("link", leaf.path, leaf.pin, app),
         "727079c8feefd792004532afc05bbcf25c7e9f55e00f5633605d76f09ed5c8a4"),
        (False, cli("package", *flags(leaf), app),
         "42602b4ec4aefee6eeee32021691e2f89359abe23166406ef5c89428223c8604"),
    ]:
        check(sha256(data).hexdigest() == digest, ("legacy executable", scalar))
        execute(folder, data, scalar, lambda n: n + 3)
    print("PASS five historical pins and import-free scalar and retained bytes")
    return leaf_src, leaf, modules["Give.Extra"]


def graphs(folder, leaf_src, leaf):
    # Both the private and exported bodies call Shift. Identically named
    # private Adjust helpers belong to different namespaces.
    line_src = project(folder, TEXT, [LEAF], LINE)
    line = pack(folder, TEXT, [line_src], [leaf])
    check([item["name"] for item in json.loads(line.path.read_bytes())["exports"]] == ["Line"],
          "private or imported declaration leaked into exports")
    app = client(folder, "Consumer", [TEXT], "Line(n)")
    exercise(folder, app, [line_src, leaf_src], line, [leaf], lambda n: 3*(n+3))
    cli("project-check", "--pack", *flags(leaf), TEXT, line_src)
    cli("project-check", "--link", *flags(leaf), line.path, line.pin, app)
    cli("project-check", "--package", *flags(line, leaf), "--entry", "Client.main", app)

    title_src = project(folder, "Give.Title", [TEXT], "public int Caption(int x){return Line(x)-1;}")
    title = pack(folder, "Give.Title", [title_src], [line], [leaf])
    title_app = client(folder, "Title", [title.name], "Caption(n)")
    exercise(folder, title_app, [leaf_src, line_src, title_src], title, [line, leaf], lambda n: 3*(n+3)-1)
    refuse("pack", *flags(line), title.name, title_src)
    refuse("package", *flags(title, line), title_app)
    refuse("link", *flags(line), title.path, title.pin, title_app)

    side_src = project(folder, "Give.Columns", [LEAF],
                       "private int Adjust(int x){return Shift(x)+5;}public int Column(int x){return Adjust(x);}")
    side = pack(folder, "Give.Columns", [side_src], [leaf])
    parts = [project(folder, "Give.Report", [TEXT], "private int Left(int x){return Line(x);}", label="Left"),
             project(folder, "Give.Report", [side.name], "public int Total(int x){return Left(x)+Column(x);}",
                     label="Right")]
    top = pack(folder, "Give.Report", parts, [line, side], [leaf])
    check(top.path.read_bytes() == cli("pack", *flags(leaf, side, line), top.name, *reversed(parts)),
          "module bytes depend on flag or file order")
    shadow = client(folder, "Shadow", [top.name], "Total(n)+Shift(n)", "private int Shift(int x){return x-20;}")
    package, plan = exercise(folder, shadow, [*parts, side_src, line_src, leaf_src],
                             top, [leaf, line, side], lambda n: 5*n-3)
    unsorted = change_dependencies(folder, top, "Unsrt", [line.record, side.record])
    refuse("package", *flags(unsorted, side, leaf, line), shadow)
    # Re-run solely from relocated artifacts. No dependency project files
    # are available in this directory and no search path is supplied.
    isolated = folder / "moved with spaces"
    isolated.mkdir()
    moved = [save(isolated / f"part{i}.json", m.path.read_bytes()) for i, m in enumerate((side, top, line, leaf))]
    moved_app = source(isolated, "Main", shadow.read_text(encoding="utf-8"))
    check(cli("package", *flags(*moved), "--entry", "Client.main", moved_app) == package, "package relocation")
    check(cli("link", *flags(moved[0], moved[3], moved[2]), moved[1].path, moved[1].pin, moved_app) == plan,
          "link relocation")
    print("PASS chains, shared diamond, private helpers, shadowing, relocation and permutation")
    return line_src, line, app, title, title_app


def boundaries(folder, leaf_src, leaf, extra, line_src, line, app, title, title_app):
    # A different private body keeps identical public metadata. Updating the
    # host pin alone must never silently rebind a previously packed parent.
    changed_src = project(folder, LEAF, [], SHIFT.replace("+3", "+5"), label="Edited")
    changed = pack(folder, LEAF, [changed_src], label="Edited")
    check(changed.pin != leaf.pin and json.loads(changed.path.read_bytes())["exports"] ==
          json.loads(leaf.path.read_bytes())["exports"], "private-only edit")
    for bad in [(), (changed,), (replace(leaf, pin=changed.pin),), (leaf, leaf), (leaf, changed)]:
        refuse("package", *flags(line, *bad), app)
        refuse("link", *flags(*bad), line.path, line.pin, app)
    refuse("package", "--module", leaf.path)
    refuse("package", *flags(line, leaf, replace(extra, pin="0"*64)), app)
    refuse("package", *flags(line), app, leaf_src)
    refuse("package", *flags(line, leaf), app, leaf_src)
    refuse("link", *flags(leaf), line.path, "0"*64, app)
    refuse("link", "--legacy-text", *flags(leaf), line.path, line.pin, app)
    refuse("package", "--legacy-text", *flags(leaf, line), app)
    refuse("project-check", "--legacy-text", "--pack", *flags(leaf), TEXT, line_src)
    refuse("pack", *flags(replace(leaf, pin=leaf.pin.upper())), TEXT, line_src)
    refuse("pack", *flags(leaf, leaf), TEXT, line_src)
    refuse("pack", *flags(leaf, changed), TEXT, line_src)
    refuse("project-check", "--pack", TEXT, line_src)
    refuse("project-check", "--link", line.path, line.pin, app)
    refuse("project-check", "--package", *flags(line), app)
    updated = pack(folder, TEXT, [line_src], [changed], label="Repacked")
    check(updated.pin != line.pin and updated.path.read_bytes() ==
          line.path.read_bytes().replace(leaf.pin.encode(), changed.pin.encode()), "unexpected parent pin change")
    exercise(folder, app, [changed_src, line_src], updated, [changed], lambda n: 3*(n+5))
    refuse("package", *flags(title, updated, changed), title_app)
    refuse("link", *flags(updated, changed), title.path, title.pin, title_app)

    # An explicit unused import still needs a pin. A totally unrelated
    # artifact is an error for pack/link. Packages can contain separate roots.
    unused_src = project(folder, "Idle", [LEAF], "public int Same(int x){return x;}")
    unused_app = client(folder, "IdleClient", ["Idle"], "Same(n)")
    unused = pack(folder, "Idle", [unused_src], [leaf])
    refuse("pack", "Idle", unused_src)
    refuse("package", *flags(unused), unused_app)
    refuse("link", *flags(changed), unused.path, unused.pin, unused_app)
    exercise(folder, unused_app, [unused_src, leaf_src], unused, [leaf], lambda n: n)
    refuse("pack", *flags(leaf, extra), TEXT, line_src)
    refuse("link", *flags(leaf, extra), line.path, line.pin, app)
    refuse("link", *flags(leaf, title), line.path, line.pin, title_app)
    check(cli("package", *flags(line, leaf, extra), app) == cli("package", *flags(line, leaf), app),
          "unrelated module affected selected graph")

    # Old v4 readers accept insignificant whitespace. Pin those original
    # bytes, even when the resulting module writes the same canonical JSON.
    spaced = save(folder / "spaced.json", b" " + leaf.path.read_bytes() + b"\r\n")
    pinned = pack(folder, TEXT, [line_src], [spaced], label="Whitespace")
    check(cli("package", *flags(spaced, pinned), app) == cli("package", *flags(leaf, line), app),
          "historical reader changed semantics")
    refuse("package", *flags(leaf, pinned), app)
    refuse("link", *flags(leaf), pinned.path, pinned.pin, app)

    for hidden in ("Shift", "Adjust", "Inc"):
        bad = client(folder, "Hidden" + hidden, [TEXT], f"Line(n)+{hidden}(n)")
        refuse("package", *flags(line, leaf, extra), bad)
        refuse("link", *flags(leaf), line.path, line.pin, bad)
    refuse("link", *flags(line, leaf), line.path, line.pin, app)
    hidden = project(folder, "Leak", [TEXT], "public int LeakIt(int n){return Shift(n);}")
    refuse("pack", *flags(leaf, line), "Leak", hidden)
    named = client(folder, "Named", [TEXT, LEAF], "Line(n)+Shift(n)")
    exercise(folder, named, [line_src, leaf_src], line, [leaf], lambda n: 4*(n+3))
    print("PASS sealed closure, missing/stale/duplicate pins, private edit, unused import and direct visibility")


def malformed(folder, leaf, extra, line, app):
    # Rehash each edited document to exercise validation beyond the file pin.
    for i, records in enumerate([[], [leaf.record, leaf.record], [extra.record],
                                 [dict(leaf.record, sha256=leaf.pin.upper())],
                                 [dict(leaf.record, sha256="0"*64)], [dict(leaf.record, name=TEXT)]]):
        bad = change_dependencies(folder, line, f"malformed{i}", records)
        refuse("package", *flags(bad, leaf, extra), app)
        refuse("link", *flags(leaf), bad.path, bad.pin, app)
    relabeled = save(folder / "downgrade.json", line.path.read_bytes().replace(b"give.module.v22", b"give.module.v4"))
    refuse("package", *flags(relabeled, leaf), app)
    # A real pin cycle cannot be constructed incrementally. Exercise the
    # namespace cycle at source admission and a self-reference at assembly.
    back = project(folder, LEAF, [TEXT], SHIFT, label="Back")
    self_ref = project(folder, LEAF, [LEAF], SHIFT, label="Self")
    left = project(folder, TEXT, [LEAF], LINE, label="LeftCycle")
    refuse("package", "--entry", "Client.main", back, left, app)
    refuse("pack", *flags(line, leaf), LEAF, back)
    refuse("pack", *flags(leaf), LEAF, self_ref)
    print("PASS malformed dependency metadata, relabel and cyclic source imports")


def contextual(folder):
    # The annotation in the middle module binds to a record in its own
    # direct imports. Visibility in the final client cannot change that.
    for name in ("Gift", "byte", "string"):
        base = project(folder, "Leaf", [], f"public record {name}{{int val;}}" +
                       f"public {name} Make(int n){{return {name}(n);}}")
        leaf = pack(folder, "Leaf", [base])
        unit = project(folder, "Middle", ["Leaf"],
                       f"public int MapIt(int n){{{name} x=Make(n);return x.val;}}")
        middle = pack(folder, "Middle", [unit], [leaf])
        for imports in (["Middle"], ["Middle", "Leaf"]):
            app = client(folder, "Use", imports, "MapIt(n)")
            exercise(folder, app, [base, unit], middle, [leaf], lambda n: n)
    print("PASS ordinary and contextual record names under direct and transitive imports")


def lexical_names(folder):
    base_src = project(folder, "Base", [],
                       "public int Plus(int Other){return Other+2;}public const int Fee=5;public record Part{int tag;}")
    base = pack(folder, "Base", [base_src])
    # A direct importer must reject hiding an imported declaration. A
    # transitive-only caller owns its parameters and locals independently.
    for name in ("Plus", "Fee", "Part"):
        for body in (f"public int M(int {name}){{return {name};}}",
                     f"public int M(int x){{var {name}=x;return {name};}}"):
            invalid = project(folder, "Hides", ["Base"], body)
            refuse("pack", *flags(base), "Hides", invalid)
    mid_src = project(folder, "Middle", ["Base"], "public int SumOf(int n){return Plus(n)+Fee+Part(n).tag;}")
    mid = pack(folder, "Middle", [mid_src], [base])
    transitive = project(folder, "Client", ["Middle"],
                         "public int main(int Plus){var Fee=Plus;var Part=Fee;return SumOf(Part);}")
    exercise(folder, transitive, [mid_src, base_src], mid, [base], lambda n: 2*n+7)

    # A sibling's exports and the caller's private names are outside a
    # library's lexical scope even when scalar link combines their bodies.
    inc_src = project(folder, "Counter", [],
                      "internal int LocalUnit(int n){return n+1;}public int Inc(int n){return LocalUnit(n);}")
    inc = pack(folder, "Counter", [inc_src])
    side_src = project(folder, "Side", ["Counter"],
                       "public int Local(int Plus){var Part=Plus;var Fee=Part;return Inc(Fee);}")
    side = pack(folder, "Side", [side_src], [inc])
    private_use = client(folder, "Inside", ["Counter", "Side"], "LocalUnit(n)")
    cli("package", "--entry", "Client.main", inc_src, side_src, private_use)
    refuse("package", *flags(inc, side), private_use)
    refuse("link", *flags(inc), side.path, side.pin, private_use)
    sibling = client(folder, "Sibling", ["Side", "Base"], "Local(n)+Plus(n)+Fee+Part(n).tag")
    exercise(folder, sibling, [side_src, inc_src, base_src], side, [inc, base], lambda n: 3*n+8)
    owner = client(folder, "Owner", ["Middle"], "SumOf(n)+Other(n)", "private int Other(int x){return x+4;}")
    exercise(folder, owner, [mid_src, base_src], mid, [base], lambda n: 3*n+11)
    print("PASS direct conflicts, transitive local names, sibling declarations and caller-private names")


def main():
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(dir=ROOT / "tmp") as temp:
        folder = Path(temp)
        leaf_src, leaf, extra = prior(folder)
        line_src, line, app, title, title_app = graphs(folder, leaf_src, leaf)
        boundaries(folder, leaf_src, leaf, extra, line_src, line, app, title, title_app)
        malformed(folder, leaf, extra, line, app)
        contextual(folder)
        lexical_names(folder)


if __name__ == "__main__":
    main()
