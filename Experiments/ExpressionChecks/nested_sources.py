# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check the physical syntax of nested record fields in archived Give source."""

import json
from pathlib import Path
from tempfile import TemporaryDirectory

from arrays import bundle, compile_give
from dependency_modules import client, exercise, flags, project, refuse, save
from indexing import check, source
from list_sources import reissue, version
from record_transforms import reissue as reissue_bundle


def verify_module(folder, name, data, number, deps=()):
    version(data, number)
    check(json.loads(data).get("dependencies", []) == [m.record for m in deps], name)
    return save(folder / (name + ".module"), data)


def modules(folder):
    app = client(folder, "Reader", ["Kit"], "Read(n)")
    # Record templates in libraries need a namespace even with no generic helper.
    unscoped = source(folder, "Unscoped", "record Box<T>{T value;}record Row{Box<int> data;}"
                      "int Read(int n){return Row(Box<int>(n)).data.value;}")
    compile_give("pack", "Unscoped", unscoped, reject="GV2085")
    # A dormant type must still be recognized before any helper is specialized.
    base = "private T Id<T>(T x){return x;}public int Read(int n){return Id(n);}"
    plain = project(folder, "Kit", [], base, label="Plain")
    nested = project(folder, "Kit", [], "private record Row{Box<int> data;}"
                     "private record Box<X>{X value;}" + base, label="Dormant")
    before = compile_give("pack", "Kit", plain)
    after = compile_give("pack", "Kit", nested)
    prior = verify_module(folder, "Original", before, 31)
    current = verify_module(folder, "Dormant", after, 33)
    check(exercise(folder, app, [plain], prior, [], lambda n: n) ==
          exercise(folder, app, [nested], current, [], lambda n: n), "dormant layout changed executable")
    compile_give("project-check", "--legacy-text", "--pack", "Kit", nested, reject="GV2128")
    compile_give("link", "--legacy-text", current.path, current.pin, app, reject="GV2128")
    for wrong in (4, 11, 14, 21, 27, 29, 31):
        compile_give("package", *flags(reissue(folder, after, 33, wrong)), app, reject="GV2128")
    # A forged dependency shape can fail at import validation before source binding.
    compile_give("package", *flags(reissue(folder, after, 33, 34)), app, reject="pinned imports")
    compile_give("package", *flags(reissue(folder, before, 31, 33)), app, reject="GV2128")

    slot = project(folder, "Store", [], "public record Slot<E>{private E value;}"
                   "public Slot<T> Seal<T>(T x){return Slot<T>(x);}"
                   "public T Value<T>(Slot<T> x){return x.value;}")
    dep = save(folder / "Store.module", compile_give("pack", "Store", slot))
    old = project(folder, "Kit", ["Store"], "public int Read(int n){return Value(Seal(n));}", label="Old")
    new = project(folder, "Kit", ["Store"], "private record Envelope<T>{private Slot<T> box;}"
                  "private T Unwrap<T>(Envelope<T> x){return Value<T>(x.box);}"
                  "public int Read(int n){return Unwrap(Envelope<int>(Seal(n)));}", label="New")
    older = compile_give("pack", *flags(dep), "Kit", old)
    newer = compile_give("pack", *flags(dep), "Kit", new)
    verify_module(folder, "Old", older, 32, [dep])
    holder = verify_module(folder, "New", newer, 34, [dep])
    exercise(folder, app, [slot, new], holder, [dep], lambda n: n)
    hidden = client(folder, "Hidden", ["Kit"], "Value(Seal(n))")
    refuse("link", *flags(dep), holder.path, holder.pin, hidden)
    refuse("package", *flags(dep, holder), hidden)
    compile_give("package", "--legacy-text", *flags(dep, holder), app, reject="GV2128")
    for wrong in (22, 28, 30, 32):
        compile_give("package", *flags(dep, reissue(folder, newer, 34, wrong)), app, reject="GV2128")
    refuse("package", *flags(dep, reissue(folder, newer, 34, 33)), app)
    compile_give("package", *flags(dep, reissue(folder, older, 32, 34)), app, reject="GV2128")
    # The private representation remains sealed when its closed product
    # is an array element. The consumer supplies no record declarations.
    array = project(folder, "Kit", ["Store"],
                    "private Slot<int>[] Save(int n){return Append(Slot<int>[](),Seal(n));}"
                    "public int Read(int n){return Value(Save(n)[0]);}", label="Slots")
    data = compile_give("pack", *flags(dep), "Kit", array)
    slots = verify_module(folder, "Slots", data, 34, [dep])
    exercise(folder, app, [slot, array], slots, [dep], lambda n: n)
    compile_give("package", *flags(dep, reissue(folder, data, 34, 32)), app, reject="GV2128")
    compile_give("link", "--legacy-text", *flags(dep), slots.path, slots.pin, app,
                 reject="Pinned dependencies require current Give")
    log = project(folder, "Kit", ["Store"],
                  "private record Log<T>{private Slot<T>[] rows;}"
                  "private Log<T> Single<T>(T x){return Log<T>(Append(Slot<T>[](),Seal<T>(x)));}"
                  "private T First<T>(Slot<T>[] xs){return Value<T>(xs[0]);}"
                  "public int Read(int n){return First(Single(n).rows);}", label="Log")
    stamped = compile_give("pack", *flags(dep), "Kit", log)
    opened = verify_module(folder, "Log", stamped, 34, [dep])
    exercise(folder, app, [slot, log], opened, [dep], lambda n: n)
    compile_give("package", *flags(dep, reissue(folder, stamped, 34, 32)), app, reject="GV2128")

    leak = project(folder, "Kit", ["Store"],
                   "public int Read(int n){return Append(Slot<int>[](),Seal(n))[0].value;}", label="Leak")
    compile_give("pack", *flags(dep), "Kit", leak, reject="GV2090")
    print("PASS nested module fields and arrays, v33/v34, stale labels, private imports and linked execution")


def archives(folder):
    cases = [{"input": str(n), "value": str(n)} for n in (-7, 0, 3)]
    base = "record Box<T>{T value;}T Id<T>(T x){return x;}"
    plain = source(folder, "Prior", base + "int main(int n){return Id(n);}", cases)
    bundle(folder, plain, 32)
    reissue_bundle(folder, plain, "give.bundle.v33")
    for i, body in enumerate((
            "record Row{Box<int> b;}int main(int n){return Row(Box<int>(n)).b.value;}",
            "record Envelope<T>{Box<T> b;}int main(int n){return Envelope<int>(Box<int>(Id(n))).b.value;}",
            "record Dormant<T>{private Box<T> b;}int main(int n){return Id(n);}",
            "int main(int n){return n+Count(Box<int>[]());}",
            "int main(int n){Box<int>[] xs=Append(Box<int>[](),Box<int>(n));return xs[0].value;}",
            "int Unused(Box<int>[] xs){return Count(xs);}int main(int n){return n;}",
            "Box<int>[] Empty(){return Box<int>[]();}int main(int n){return n+Count(Empty());}",
            "Box<T>[] New<T>(T x){return Append(Box<T>[](),Box<T>(x));}"
            "T First<T>(Box<T>[] xs){return xs[0].value;}int main(int n){return First(New(n));}",
            "int Unused<T>(Box<T>[] xs){return Count(xs);}int main(int n){return n;}",
            "record Log<T>{Box<T>[] xs;}T Head<T>(Log<T> log,T seed){"
            "foreach(var x in log.xs){return x.value;}return seed;}"
            "int main(int n){return Head(Log<int>(Append(Box<int>[](),Box<int>(n))),0);}",
            "record Bins{Box<int>[] xs;}int main(int n){"
            "return Bins(Append(Box<int>[](),Box<int>(n))).xs[0].value;}")):
        app = source(folder, f"Nested{i}", base + body, cases)
        plan = compile_give("project-plan", app)
        check(compile_give("project-bundle-schema", "--nested-field-source", app).strip() == b"give.bundle.v33",
              "incorrect source schema")
        compile_give("project-bundle-schema", "--inference-source", app, reject="give.bundle.v33")
        compile_give("project-plan", "--legacy-text", app, reject="GV2128")
        _, verified = bundle(folder, app, 33)
        check(verified == json.loads(plan), "nested record plan changed on replay")
        for wrong in (28, 29, 30, 31, 32):
            reissue_bundle(folder, app, f"give.bundle.v{wrong}")
    # No constructed field is required to exercise a new open call.
    # The fixed key and the forwarded payload may close to identical types.
    for i, body in enumerate((
            "T Pick<K,T>(K key,T value){return value;}"
            "T Keep<T>(T x){return Pick<int,T>(0,x);}"
            "int main(int n){return Keep(n);}",
            "T Pick<A,T>(A key,T value){return value;}"
            "T Keep<T>(string key,T x){return Pick<string,T>(key,x);}"
            'int main(int n){return Keep("key",n);}',
            "T Ignore<T>(T x,text note){return x;}int main(int n){return n;}",
            "record Bind<A,B>{A k;B v;}T Get<K,T>(Bind<K,T> b){return b.v;}"
            'T Note<T>(T x){return Get<string,T>(Bind<string,T>("key",x));}'
            "T Copy<T>(T x){return Get<bool,T>(Bind<bool,T>(true,Note<T>(x)));}"
            "int main(int n){return Copy(n);}")):
        app = source(folder, f"Bound{i}", body, cases)
        expected = json.loads(compile_give("project-plan", app))
        _, verified = bundle(folder, app, 33)
        check(verified == expected, "fixed argument replay changed the plan")
        compile_give("project-plan", "--legacy-text", app, reject="GV2128")
        reissue_bundle(folder, app, "give.bundle.v32")
    print("PASS nested fields and fixed argument source archives, v33 syntax and rehashed earlier revisions")


if __name__ == "__main__":
    with TemporaryDirectory() as temp:
        for test in (modules, archives):
            directory = Path(temp) / test.__name__
            directory.mkdir()
            test(directory)
