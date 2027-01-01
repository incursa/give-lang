# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Black-box admissions, public entry selection, deployment and retry checks."""
import json
from catalog import generator, ports, read_catalog
from replay import (LIB, MODEL, HOST, Path, TemporaryDirectory, chain, check, compile_case,
                    functions, linear, main_function, repeated, request, root, run, serve, write_source)


def source_limits(folder):
    path = write_source(folder, "Main", main_function("return n+1;"))
    baseline, _ = run(LIB, "package", path)
    for flag in ("--units", "--source-bytes", "--declarations"):
        for invalid in ("0", "-1", "2147483648"):
            check(run(LIB, "package", flag, invalid, path, allowed=flag)[1], (flag, invalid))
    high = ("--units", "4097", "--source-bytes", "67108865", "--declarations", "65537")
    check(run(LIB, "package", *high, path)[0] == baseline, "explicit build allowances")

    # Vary UTF-8 bytes independently of executable work. A byte over the
    # aggregate budget must fail before publication, even across two files.
    small = path.read_bytes()
    for size in ((1 << 20) - 1, 1 << 20, (1 << 20) + 1, (8 << 20) + 1):
        path.write_bytes((small + "//é".encode()).ljust(size))
        check(path.stat().st_size == size, size)
        check(run(LIB, "package", path)[0] == baseline, ("default", size))
        check(run(LIB, "package", "--source-bytes", str(size), path)[0] == baseline, size)
        check(run(LIB, "package", "--source-bytes", str(size - 1), path, allowed="--source-bytes")[1], size)
    check(run(LIB, "package", "--legacy-text", path, allowed="unit limit")[1], "legacy reader")
    other = write_source(folder, "Other", "namespace Other; private int F(){return 1;}")
    total = path.stat().st_size + other.stat().st_size
    check(run(LIB, "package", "--source-bytes", str(total - 1), path, other, allowed="--source-bytes")[1], "sum")
    check(run(LIB, "package", "--source-bytes", str(total), path, other)[0] == baseline, "exact sum")
    path.write_bytes(small.ljust(1 << 20) + b"\xff")
    check(run(LIB, "package", path, allowed="invalid UTF-8 at byte offset 1048576")[1], "invalid UTF-8")
    print("PASS package source budgets, exact UTF-8 counts, legacy and invalid inputs")


def checks(folder):
    source_limits(folder)
    path = write_source(folder, "Program", repeated(6))
    size = path.stat().st_size
    for flag, value in (("--source-bytes", size), ("--declarations", 8)):
        check(run(LIB, "package", flag, str(value-1), path, allowed=flag)[1], flag)
        app, _ = run(LIB, "package", flag, str(value), path)
        root(app, "Audit.main", 4, 960)
    artifact = Path(folder, "package.json")
    artifact.write_bytes(app)
    long = request("00004")
    small = request("4")
    for arg in ("0", "65536"):
        rows, _ = run(HOST, "--serve", artifact, "--proof-slots", arg, "--frame-bytes",
                      str(len(small)), data=long+b"\n"+small+b"\n")
        a, b = map(json.loads, rows.splitlines())
        check(a["failure"] == "InvalidRequest" and b["value"] == "960", (a, b))
    row, _ = run(HOST, "--serve", artifact, "--frame-bytes", str(len(long)), data=long)
    check(json.loads(row)["value"] == "960", row)
    for flag, limit in (("--frame-bytes", "0"), ("--proof-slots", "-1"), ("--call-limit", "-1"),
                        ("--iteration-limit", "-1"), ("--iteration-limit", "9223372036854775808")):
        check(run(HOST, "--serve", artifact, flag, limit, allowed=flag)[1], flag)

    # R6 demands 127 distinct frames. The unchosen branch demands none.
    gated = compile_case("quota", repeated(6).replace("return R6(n);",
                         "return if(n==0){0}else{R6(n)};"), "package")
    artifact.write_bytes(gated)
    for flags in ([], ["--checked"]):
        for limit in (0, 126, 127):
            out, _ = run(HOST, "--serve", artifact, "--call-limit", str(limit), *flags,
                         data=b"\n".join([small, request("0"), small]))
            active, inactive, retry = map(json.loads, out.splitlines())
            check(active == retry and inactive["value"] == "0", out)
            if limit < 127:
                check(active["failure"] == "CallLimit" and str(limit+1) in active["detail"], out)
            else:
                check(active["value"] == "960", out)

    # A break is a visit. It neither charges the rest of the input nor dispatches Inc.
    loops = write_source(folder, "Visits", """
        namespace Audit;
        int Inc(int n){return n+1;}
        public int main(int n){
            var sum=0;
            for(var i=0;i<n;i++){
                if(i==2){break;}
                sum=Inc(sum);
            }
            return sum;
        }
    """)
    for kind in ([], ["--catalog"]):
        artifact.write_bytes(run(LIB, "package", *kind, loops)[0])
        for flags in ([], ["--checked"]):
            for visits, calls, error in ((3, 2, None), (2, 2, "IterationLimit"),
                                         (3, 1, "CallLimit"), (0, 0, "IterationLimit")):
                out, _ = run(HOST, "--serve", artifact, *kind, "--iteration-limit", str(visits),
                             "--call-limit", str(calls), *flags,
                             data=b"\n".join(map(request, ["1000000", "0", "1000000"])))
                first, empty, again = map(json.loads, out.splitlines())
                check(first == again and empty["value"] == "0", out)
                check(first["failure"] == error and first["value"] == ("2" if not error else None), out)

    # A staged publication must be dropped on exhaustion. The next request can still commit.
    staged = write_source(folder, "Staged", """
        namespace Calendar.Api;
        ordered calendar bool Admit();
        ordered calendar long Publish(long ticks);
        public int main(int n){
            if(Admit()){
                var ack=Publish(Widen(n));
                var visits=n+Narrow(ack);
                var sum=0;
                for(var i=0;i<visits;i++){sum=sum+1;}
                return sum;
            }else{return -1;}
        }
    """)
    artifact.write_bytes(run(LIB, "package", staged)[0])
    for flags in ([], ["--checked"]):
        data = b"\n".join(json.dumps(dict(id="r", entry="Calendar.Api.main", args=[n], policy="allow")).encode()
                          for n in ("2", "1"))
        rows, _ = run(HOST, "--serve", artifact, "--calendar", *flags, "--iteration-limit", "1", data=data)
        failed, ok = map(json.loads, rows.splitlines())
        check(failed["failure"] == "IterationLimit" and failed["publication"] is None
              and failed["calls"] == ["Admit", "Publish"], rows)
        check(ok["publication"] == {"sequence": 1, "value": "1"} and ok["value"] == "1", rows)

    source = main_function(linear(310) + "return if(n==0){7}else{v309 + 1/n};")
    split = compile_case("split-guard", source, "package")
    for mode in (False, True):
        rows = serve(split, [request(str(n)) for n in (0, 1, 2147483647)], mode)
        check([r["value"] for r in rows] == ["7", "312", None] and rows[-1]["failure"] == "Overflow", rows)
    root(compile_case("long-chain", chain(512), "package"), "Audit.main", 4, 4)

    # The same exports must fit a single package or a catalog.
    path.write_text(functions(1025))
    monolith, _ = run(LIB, "package", "--declarations", "1025", path)
    check(len(json.loads(monolith)["exports"]) == 1025, "lost public entries")
    check(run(LIB, "package", "--catalog", "--declarations", "1024", path, allowed="--declarations")[1], "binding")
    blob, _ = run(LIB, "package", "--catalog", "--declarations", "1025", path)
    check(run(LIB, "package", "--catalog", path)[0] == blob, "default declarations")
    artifact.write_bytes(blob)
    check(sum(1 for _ in read_catalog(artifact)) == 1025, "lost exports")
    paths = [write_source(folder, f"S{i}", f"namespace S{i}; public int F(int n){{return n+{i};}}")
             for i in range(65)]
    check(run(LIB, "package", "--units", "64", *paths, allowed="--units")[1], "units")
    check(run(LIB, "package", *paths)[0] == run(LIB, "package", "--units", "65", *paths)[0], "default units")
    blob, _ = run(LIB, "package", "--catalog", "--units", "65", *paths)
    again, _ = run(LIB, "package", "--catalog", "--units", "65", *reversed(paths))
    check(blob == again, "file order")
    message = request("3").replace(b"Audit.main", b"S64.F")
    for bad, reason in ((blob[:-1], "segment size"), (blob+b"!", "Trailing"),
                        (blob[:-1]+bytes([blob[-1]^1]), "Changed"), (b"X"+blob[1:], "Unsupported")):
        artifact.write_bytes(bad)
        check(run(HOST, "--serve", artifact, "--catalog", data=message, allowed=reason)[1], reason)
    artifact.write_bytes(blob)
    reply, _ = run(HOST, "--serve", artifact, "--catalog", data=message)
    check(json.loads(reply)["value"] == "67", reply)
    path.write_text("namespace X; read int Get(); public int Bad(){return Get();}")
    check(run(LIB, "package", "--catalog", paths[0], path, allowed="pure definitions")[1], "authority")
    # Reject a deep back-edge during binding even if only one root is selected.
    for i, item in enumerate(paths):
        item.write_text(f"namespace S{i}; import S{(i+1)%65}; public int F{i}(int n){{return n;}}")
    check(run(LIB, "package", "--units", "65", "--entry", "S0.F0", *paths,
              allowed="Cyclic import")[1], "import cycle")
    print("PASS budgets, retry, deep calls, split branches, 65 units, 1025 declarations, damaged catalogs")


def model(folder):
    paths = []
    for i in range(25):
        for kind in ("schedule", "entries"):
            paths.append(write_source(folder, f"{kind}{i}", "\n".join(generator[kind](i))+"\n"))
    app, _ = run(LIB, "package", *paths)
    original = Path(folder, "application.json")
    original.write_bytes(app)
    data, expected = ports["requests"](range(25))
    for extension in ("gasm", "gmb"):
        encoded = Path(folder, "application."+extension)
        restored = Path(folder, extension+".json")
        run(MODEL, "owned", original, encoded)
        run(MODEL, "owned", encoded, restored)
        check(restored.read_bytes() == app, "changed executable")
        for flags in ([], ["--checked"]):
            out, _ = run(HOST, "--serve", restored, *flags, data=data)
            ports["verify"](out, expected)
        print(json.dumps(dict(rows=len(expected), jsonBytes=len(app), encoding=extension,
                              bytes=encoded.stat().st_size)), flush=True)


if __name__ == "__main__":
    import sys
    with TemporaryDirectory() as folder:
        checks(folder)
        if sys.argv[1:] == ["--model"]:
            model(folder)
