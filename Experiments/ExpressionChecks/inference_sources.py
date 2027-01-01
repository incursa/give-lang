# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Admission of exact unary input inference in physical files and source archives."""

import json
from pathlib import Path
from tempfile import TemporaryDirectory

from arrays import bundle, compile_give
from dependency_modules import client, exercise, flags, project, refuse, save
from indexing import check, source
from list_sources import reissue, version
from record_transforms import reissue as reissue_bundle

ID = "T Id<T>(T value){return value;}"


def local(folder):
    # The dormant declaration needs the same reader as a demanded call.
    app = client(folder, "Local", ["Kit"], "Echo(n)")
    for i, body in enumerate(("return Id(n);", "return n;}private int Unused(int n){return Id(n);")):
        def library(call):
            return project(folder, "Kit", [], "private " + ID + "public int Echo(int n){" +
                           body.replace("Id(n)", call) + "}", label=f"Kit{i}{len(call)}")
        old = library("Id<int>(n)")
        new = library("Id(n)")
        explicit = compile_give("pack", "Kit", old)
        inferred = compile_give("pack", "Kit", new)
        version(explicit, 11)
        version(inferred, 31)
        prior = save(folder / "Prior.module", explicit)
        current = save(folder / "New.module", inferred)
        check(prior.pin != current.pin, "omitted argument lost source identity")
        def plans(path, module):
            return exercise(folder, app, [path], module, [], lambda n: n)
        check(plans(old, prior) == plans(new, current), "local inference changed execution")
        compile_give("project-check", "--legacy-text", "--pack", "Kit", new, reject="GV2127")
        compile_give("link", "--legacy-text", current.path, current.pin, app, reject="GV2127")
        for wrong in (4, 11, 13, 21, 23, 25, 27, 29):
            compile_give("package", *flags(reissue(folder, inferred, 31, wrong)), app, reject="GV2127")
        compile_give("package", *flags(reissue(folder, explicit, 11, 31)), app, reject="GV2127")
    print("PASS local and dormant v31 modules and explicit v11 plan identity")


def imported(folder):
    series = project(folder, "Sequence", [], "public " + ID)
    leaf = save(folder / "Sequence.module", compile_give("pack", "Sequence", series))
    sibling = project(folder, "Kit", [], "private int Twice(int n){return n+n;}", label="Twice")
    app = client(folder, "UseKit", ["Kit"], "Read(n)")
    def code(expr, tag):
        fn = project(folder, "Kit", ["Sequence"], "public int Read(int n){return " + expr + ";}", label=tag)
        packed = compile_give("pack", *flags(leaf), "Kit", sibling, fn)
        check(compile_give("pack", *flags(leaf), "Kit", fn, sibling) == packed, "caller order changed pin")
        check(json.loads(packed)["dependencies"] == [leaf.record], "only direct imports")
        module = save(folder / (tag + ".module"), packed)
        return packed, module, exercise(folder, app, [series, fn, sibling], module, [leaf], lambda n: n)
    plain, prior, explicit = code("Id<int>(Id<int>(n))", "Explicit")
    inferred, wrapper, plans = code("Id(Id(n))", "Inferred")
    version(plain, 22)
    version(inferred, 32)
    check(plans == explicit and prior.pin != wrapper.pin, "wrong dependent module identity")
    compile_give("package", "--legacy-text", *flags(leaf, wrapper), app, reject="GV2127")
    for wrong in (22, 24, 26, 28, 30):
        compile_give("package", *flags(leaf, reissue(folder, inferred, 32, wrong)), app, reject="GV2127")
    compile_give("package", *flags(leaf, reissue(folder, plain, 22, 32)), app, reject="GV2127")
    edited = project(folder, "Sequence", [], "public " + ID.replace("value;", "(value);"), label="Edit")
    changed = save(folder / "Edit.module", compile_give("pack", "Sequence", edited))
    check(changed.pin != leaf.pin, "edited template did not change the pin")
    refuse("package", *flags(wrapper, changed), app)
    refuse("link", *flags(changed), wrapper.path, wrapper.pin, app)
    hidden = client(folder, "Hidden", ["Kit"], "Id(n)")
    refuse("package", *flags(wrapper, leaf), hidden)
    refuse("link", *flags(leaf), wrapper.path, wrapper.pin, hidden)
    print("PASS v32 direct template dependencies, order, stale pins and hidden-name rejection")


def archives(folder):
    cases = [{"input": str(n), "value": str(n)} for n in (-7, 0, 3)]
    for i, source_code in enumerate((
            ID + "int main(int n){return Id(n);}",
            ID + "int Unused(int n){return Id(n);}int main(int n){return n;}",
            "record Box<T>{private T value;}" + ID + "int main(int n){return Id(n);}")):
        new = source(folder, f"New{i}", source_code, cases)
        old = source(folder, f"Old{i}", source_code.replace("Id(n)", "Id<int>(n)"), cases)
        plan = compile_give("project-plan", new)
        check(compile_give("project-plan", old) == plan, "bundle inference changed plan")
        check(compile_give("project-bundle-schema", "--inference-source", new).strip() == b"give.bundle.v32", new)
        compile_give("project-bundle-schema", "--inference-source", old, reject="give.bundle.v32")
        compile_give("project-bundle-schema", "--collection-source", new, reject="give.bundle.v32")
        compile_give("project-plan", "--legacy-text", new, reject="GV2127")
        _, executable = bundle(folder, new, 32)
        check(json.loads(plan) == executable, "inferred plan changed at verify")
        for wrong in (28, 29, 30, 31):
            reissue_bundle(folder, new, f"give.bundle.v{wrong}")
        _, explicit = bundle(folder, old, 31 if i == 2 else 20)
        check(explicit == executable, "closed plan changed with explicit arguments")
        reissue_bundle(folder, old, "give.bundle.v32")
    print("PASS v32 source bundles, older labels, dormant helper and private template")


if __name__ == "__main__":
    with TemporaryDirectory() as temp:
        for test in (local, imported, archives):
            directory = Path(temp) / test.__name__
            directory.mkdir()
            test(directory)
