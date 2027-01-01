# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""The reader must know the grammar even if the marked body is dormant."""
import json
import sys
from pathlib import Path
from tempfile import TemporaryDirectory

from arrays import bundle, compile_give, pin
from dependency_modules import client, execute, exercise, flags, project, save
from indexing import LIBRARY, PREVIEW, check, source
from primitives import rejected

LAST = "T Last<T>(T[] xs,T seed){var a=seed;foreach(T item in xs){a=item;}return a;}"


def version(data, number):
    check(json.loads(data)["schema"] == f"give.module.v{number}", data[:100])


def reissue(folder, data, old, new):
    tag = f"give.module.v{old}".encode()
    check(data.count(tag) == 1, "missing original schema")
    return save(folder / "relabel.module", data.replace(tag, f"give.module.v{new}".encode()))


def modules(folder):
    for scoped in (False, True):
        library = "namespace Price;public " if scoped else ""
        consumer = "namespace Client;import Price;public " if scoped else ""
        def pack(comma):
            unit = source(folder, "Price", library + "int Cost(int n" + comma + "){return n+3;}")
            return compile_give("pack", "Price", unit)
        def use(comma):
            return source(folder, "Consumer", consumer + "int main(int n){return Cost(n" + comma + ");}")

        before = pack("")
        plain = 4 if scoped else 1
        version(before, plain)
        old = save(folder / "plain.module", before)
        now = pack(",/*line\r\n*/")
        version(now, 23)
        new = save(folder / "new.module", now)
        original = use("")
        expected = compile_give("link", old.path, old.pin, original)
        check(compile_give("link", new.path, new.pin, original) == expected, "parameter list changed the plan")
        compile_give("link", "--legacy-text", new.path, new.pin, original, reject="GV2123")
        app = use(",\n")
        check(compile_give("link", old.path, old.pin, app) == expected, "call changed the plan")
        compile_give("link", "--legacy-text", old.path, old.pin, app, reject="GV2123")
        for data, prev, wrong in ((before, plain, 23), (now, 23, plain), (now, 23, 21)):
            invalid = reissue(folder, data, prev, wrong)
            compile_give("link", invalid.path, invalid.pin, app, reject="GV2123")
        execute(folder, expected, True, lambda n: n + 3)
    print("PASS flat and scoped module readers, unchanged scalar plans and legacy link rejection")


def dependencies(folder):
    pub = project(folder, "Core", [], "public int Add(int n){return Inc(n);}", label="Public")
    hidden = project(folder, "Core", [], "private int Inc(int n,\n){return n+3;}", label="Private")
    data = compile_give("pack", "Core", pub, hidden)
    check(data == compile_give("pack", "Core", hidden, pub), "file order changed the source identity")
    version(data, 23)
    core = save(folder / "Core.module", data)
    for suffix, level in [("", 22), (",\n", 24)]:
        layer = project(folder, "Price", ["Core"], f"public int Cost(int n){{return Add(n{suffix});}}")
        content = compile_give("pack", *flags(core), "Price", layer)
        version(content, level)
        check(json.loads(content)["dependencies"] == [core.record], "wrong direct dependency")
        module = save(folder / "Price.module", content)
        app = client(folder, "Account", ["Price"], "Cost(n)")
        exercise(folder, app, [pub, hidden, layer], module, [core], lambda n: n + 3)
        bad = reissue(folder, content, level, 24 if level == 22 else 22)
        compile_give("package", *flags(bad, core), app, reject="GV2123")
        rejected("dotnet", LIBRARY, "link", module.path, module.pin, app)
    # A stale grammar must fail before the relabeled source can run a build.
    unit = project(folder, "Rate", [], "private const int K=7/2;public int Fee(int n,\n){return K+n;}")
    data = compile_give("pack", "Rate", unit)
    trap = data.replace(b"7/2", b"7/0")
    check(trap != data, "initializer missing")
    app = client(folder, "Invoice", ["Rate"], "Fee(n)")
    wrong = reissue(folder, trap, 23, 21)
    compile_give("package", *flags(wrong), app, reject="GV2123")
    compile_give("package", *flags(save(folder / "Zero.module", trap)), app, reject="GV2015")
    print("PASS dependency schemas, complete closure, dormant files and refusal before constant evaluation")


def templates(folder):
    library = project(folder, "Lists", [], "public " + LAST)
    app = client(folder, "Use", ["Lists"], "Last<int>(Append(int[](),n),7)")
    data = compile_give("pack", "Lists", library)
    version(data, 23)
    module = save(folder / "Lists.module", data)
    actual = compile_give("package", *flags(module), app)
    check(actual == compile_give("package", "--entry", "Client.main", app, library), "generic substitution")
    execute(folder, actual, False, lambda n: n)
    for label in (13, 20, 21):
        bad = reissue(folder, data, 23, label)
        compile_give("package", *flags(bad), app, reject="GV2123")
    compile_give("project-check", "--legacy-text", "--pack", "Lists", library, reject="GV2123")
    print("PASS open foreach marker before specialization and after import")


def bundles(folder):
    base = "public int main(int n){return n+3;}"
    older = source(folder, "Prior", "namespace App;public int main(int n){var a=n;a+=3;return a;}")
    compile_give("project-bundle-schema", "--list-source", older, reject="give.bundle.v28")
    check(compile_give("project-bundle-schema", older).strip() == b"give.bundle.v27", "older tag")
    for name, body in (
        ("Dormant", "private int F(int n,\n){return n;}" + base),
        ("Open", "private " + LAST + base),
        ("Closed", "private " + LAST + "public int main(int n){int x=n;x+=3;"
         "return Last<int>(Append(int[](),x),0,\n);}"),
    ):
        app = source(folder, name, "namespace App;" + body, [
            {"input": str(n), "value": str(n+3)} for n in (-1, 0, 45)])
        check(compile_give("project-bundle-schema", "--list-source", app).strip() == b"give.bundle.v28", name)
        compile_give("project-bundle-schema", "--expression-source", app, reject="give.bundle.v28")
        for mode in ("--legacy-text", "--rebuild-original"):
            rejected("dotnet", LIBRARY, "project-plan", mode, app)
        path = folder / "forbidden.zip"
        rejected(sys.executable, PREVIEW, "bundle", "--legacy-text", app, path)
        check(not path.exists(), "legacy builder published new syntax")
        _, plan = bundle(folder, app, 28)
        check(plan == json.loads(compile_give("project-plan", app)), "bundle changed executable plan")
    print("PASS three list-source archives, exact replay, earlier tags rejected")


if __name__ == "__main__":
    with TemporaryDirectory() as tmp:
        for group in (modules, dependencies, templates, bundles):
            group(Path(tmp))
