# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check loop-carried record source modules with the Release Library and RequestHost."""
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from arrays import compile_give, pin
from indexing import LIBRARY, check, source
from primitives import call, rejected

SCHEMA = b"give.module.v16"


def prior(folder):
    # Packed at 4aa68a7. Merely reading a record or carrying a record with
    # array storage already worked and must not change the source identity.
    samples = [
        ("Old", "int Keep(int n){return n;}", 1,
         "03a88ccbe0b36e20b9f903f841903c681bd6c6c475e6d09907d5af2f3809ee7e"),
        ("Prior", "namespace Prior;private record R{int x;}public int Total(int n){var r=R(1);"
         "var v=0;for(var i=0;i<n;i++){v=v+r.x;}return v;}", 4,
         "00446192aba78169afbf6a2a83a8da95f5ad4661e1a7785cdcb2d8f4136cd2f3"),
        ("Legacy", "namespace Legacy;private record Bag{int[] values;}public int Size(int n){"
         "var b=Bag(int[]());for(var i=0;i<n;i++){b=Bag(Append(b.values,i));}return Count(b.values);}", 14,
         "76fca5d3cc681a3bbf028817cb31a112d945851d6818493f6a6db99e3202e156"),
        ("Buffer", "namespace Buffer;public int Size(int n){var a=int[]();"
         "for(var i=0;i<n;i++){a=Append(a,i);}return Count(a);}", 14,
         "bac63d579d19790ba56f356a055c1a994d6259f299c83c2508206199a84c8e94"),
        ("Collections", None, 15, "19ad2b0c0c77354c9975a167c095bd3fbd133abfd2f91c601b9cdbd54174ac72")]
    for name, text, version, digest in samples:
        path = source(folder, name, text) if text else "examples/collections/Dictionary.gv"
        data = compile_give("pack", name, path)
        check(pin(data) == digest, name)
        wrong = data.replace(f"give.module.v{version}".encode(), SCHEMA)
        test = folder / "wrong.module"
        test.write_bytes(wrong)
        client = source(folder, "Test", "int main(int n){return Keep(n);}" if version == 1 else
                        f"namespace Test;import {name};public int main(int n){{return n;}}")
        compile_give("link", test, pin(wrong), client, reject="does not match")
    print("PASS five prior module pins and false upgrades")


def exercise(folder, name, code, answers, *, flat=False):
    files = [source(folder, name + str(i), text) for i, text in enumerate(code)]
    client = source(folder, "App", ("" if flat else f"namespace App;import {name};public ") +
                    "int main(int n){return Total(n);}")
    data = compile_give("pack", name, *files)
    check(json.loads(data)["schema"] == SCHEMA.decode(), data[:120])
    if len(files) > 1:
        check(compile_give("pack", name, *reversed(files)) == data, "file order")
    module = folder / (name + ".module")
    module.write_bytes(data)
    rejected("dotnet", LIBRARY, "project-check", "--legacy-text", "--pack", name, *files)
    compile_give("link", "--legacy-text", module, pin(data), client, reject="GV2092")
    compile_give("link", module, "0" * 64, client, reject="pin")
    target = folder / (name + ".json")
    rows = [("App.main", [str(n)], str(value), None) for n, value in answers]
    if not flat:
        compile_give("package", "--legacy-text", "--module", module, pin(data), client, reject="GV2092")
        package = compile_give("package", "--module", module, pin(data), client)
        check(package == compile_give("package", "--entry", "App.main", client, *files), name)
        target.write_bytes(package)
        call(target, rows)
    target.write_bytes(compile_give("link", module, pin(data), client))
    call(target, rows, scalar=True)

    # Supply a fresh digest on every altered document. Use the same loading
    # path that accepted the original, including array-backed record state.
    command = ["link"] if flat else ["package", "--module"]
    for wrong in [data + b" ", data.replace(b'"Total"', b'"Other"', 1),
                  *(data.replace(SCHEMA, f"give.module.v{v}".encode()) for v in (1, 4, 11, 13, 14, 15))]:
        check(wrong != data, data[:256])
        module.write_bytes(wrong)
        rejected("dotnet", LIBRARY, *command, module, pin(wrong), client)
    print("PASS", name, "v16", pin(data))


def main(folder):
    prior(folder)
    one = "int Total(int n){var r=R(1);for(var i=0;i<n;i++){r=R(r.x+i);}return r.x;}"
    exercise(folder, "Flat", ["record R{int x;} " + one], [(0, 1), (4, 7)], flat=True)
    exercise(folder, "Sum", [
        "namespace Sum;private record Pair{int x;int y;}",
        "namespace Sum;private T Keep<T>(T x){return x;}public int Total(int n){var r=Pair(0,1);for(var i=0;i<n;i++){"
        "r=Pair(r.x+r.y,r.y+1);}return Keep<int>(r.x);}"
    ], [(0, 0), (5, 15)])
    exercise(folder, "Dormant", [
        "namespace Dormant;private record R{int x;}private " + one.replace("Total", "Hidden") +
        "public int Total(int n){return n;}"
    ], [(7, 7)])
    exercise(folder, "Mixed", [
        "namespace Mixed;private record R{int x;}public int Total(int n){"
        "var r=R(1);var a=int[]();for(var i=0;i<n;i++){a=Append(a,r.x);r=R(r.x+i);}"
        "return Count(a)+r.x;}"
    ], [(0, 1), (4, 11)])


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        main(Path(directory))
