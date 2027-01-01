# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Source-version and executable compatibility for projected generic foreach."""

import json
from pathlib import Path
from tempfile import TemporaryDirectory

from arrays import bundle, compile_give
from dependency_modules import client, exercise, flags, project, save
from indexing import check, source
from list_sources import reissue, version
from record_transforms import reissue as reissue_bundle, row

SERIES = "record Series<T>{T[] values;}"
COPY = ("Series<T> Copy<T>(Series<T> xs){T[] copy=T[]();"
        "foreach(T item in xs.values){copy=Append(copy,item);}return Series<T>(copy);}")
READ = "Copy<int>(Series<int>(Append(int[](),n))).values[0]"


def modules(folder):
    # The calls in a template's body and the code consuming it have
    # independent readers. Only a module's own syntax affects its tag.
    library = project(folder, "SeriesOps", [], "public " + SERIES + "public " + COPY)
    data = compile_give("pack", "SeriesOps", library)
    version(data, 25)
    ops = save(folder / "SeriesOps.module", data)
    direct = client(folder, "Direct", ["SeriesOps"], READ)
    exercise(folder, direct, [library], ops, [], lambda n: n)
    for old in (13, 21, 23):
        wrong = reissue(folder, data, 25, old)
        compile_give("package", *flags(wrong), direct, reject="GV2124")
    compile_give("link", "--legacy-text", ops.path, ops.pin, direct, reject="GV2124")

    app = client(folder, "Import", ["Pricing"], "Review(n)")
    use = project(folder, "Pricing", ["SeriesOps"], "public int Review(int n){return " + READ + ";}")
    plain = compile_give("pack", *flags(ops), "Pricing", use)
    version(plain, 22)
    layer = save(folder / "Pricing.module", plain)
    exercise(folder, app, [library, use], layer, [ops], lambda n: n)
    compile_give("package", *flags(reissue(folder, plain, 22, 26), ops), app, reject="GV2124")

    # A private traversal in a second source file still determines the
    # reader for the whole namespace. Its order on the command line cannot.
    fee = project(folder, "Fee", [], "public int Plus(int n){return n+1;}")
    add = save(folder / "Fee.module", compile_give("pack", "Fee", fee))
    hidden = "private " + SERIES + "private " + COPY + "private int Owned(int n){return " + READ + ";}"
    helper = project(folder, "Pricing", [], hidden, label="Hidden")
    price = project(folder, "Pricing", ["Fee"], "public int Review(int n){return Plus(Owned(n));}")
    pinned = compile_give("pack", *flags(add), "Pricing", helper, price)
    check(pinned == compile_give("pack", *flags(add), "Pricing", price, helper), "source order")
    version(pinned, 26)
    shifted = save(folder / "Shifted.module", pinned)
    check(json.loads(pinned)["dependencies"] == [add.record], "direct import")
    exercise(folder, app, [helper, price, fee], shifted, [add], lambda n: n + 1)
    for old in (22, 24):
        wrong = reissue(folder, pinned, 26, old)
        compile_give("package", *flags(add, wrong), app, reject="GV2124")
    print("PASS source versions 25/26, direct and hidden template bodies, reordered files, dependency pins")


def archive(folder, app):
    original = compile_give("project-plan", app)
    check(compile_give("project-bundle-schema", "--projection-source", app).strip()
          == b"give.bundle.v30", app)
    for old in ("--list-source", "--record-transform-source"):
        compile_give("project-bundle-schema", old, app, reject="give.bundle.v30")
    _, plan = bundle(folder, app, 30)
    check(json.loads(original) == plan, "plan changed at verification")
    for wrong in ("give.bundle.v28", "give.bundle.v29"):
        reissue_bundle(folder, app, wrong)
    return plan


def bundles(folder):
    cases = [{"input": str(n), "value": str(n)} for n in (-8, 0, 10)]
    helpers = "private " + SERIES + "private " + COPY
    main = "public int main(int n){return " + READ + ";}"
    archive(folder, source(folder, "Copy", "namespace Client;" + helpers + main, cases))

    # Only the terminal expression is new. The loop itself is v23 syntax.
    original = ("T[] Repeat<T>(T[] xs){var r=T[]();foreach(var x in xs)"
                "{r=Append(r,x);}return r;}")
    before = source(folder, "Base", original + "int main(int n){return n;}", cases)
    compile_give("project-bundle-schema", "--projection-source", before, reject="give.bundle.v30")
    marked = original.replace("return r;", "return (r);")
    after = source(folder, "Dormant", marked + "int main(int n){return n;}", cases)
    check(archive(folder, after) == json.loads(compile_give("project-plan", before)), "dormant syntax")

    # v30 carries the same v2 record boundary when the program also
    # outgrows the compact scalar graph. The pre-existing archive stays v29.
    chain = "".join(f"var t{i}={'n' if not i else 't' + str(i-1)}+1;" for i in range(150))
    grow = "int Grow(int n){" + chain + "return t149;}"
    program = "record Row{int n;}" + grow + "Row main(Row r){return Row(Grow(r.n));}"
    normal = source(folder, "Normal", program)
    check(compile_give("project-bundle-schema", normal).strip() == b"give.bundle.v29", normal)
    wide = [{"input": json.dumps(row("Row", n="7")), "value": row("Row", n="157")},
            {"input": json.dumps(row("Row", n="2147483647")), "failure": "Overflow"}]
    model = archive(folder, source(folder, "Wide", marked + program, wide))
    check(model["schema"] == "give.transform.v2" and
          model == json.loads(compile_give("project-plan", normal)), "changed record boundary")
    print("PASS projected, dormant and record transform source bundles, v28/v29 relabel refusals")


if __name__ == "__main__":
    with TemporaryDirectory() as tmp:
        modules(Path(tmp))
        bundles(Path(tmp))
