# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""After building Library and RequestHost in Release, run python3 -B Experiments/TypesBcl/ArrayDomainProbes/check.py."""
from hashlib import sha256
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

EXPERIMENTS = Path(__file__).resolve().parents[2]
LIB = EXPERIMENTS / "Library/bin/Release/net10.0/Monad.Library.dll"
HOST = EXPERIMENTS / "RequestHost/bin/Release/net10.0/RequestHost.dll"


def run(*args, data=b""):
    result = subprocess.run(["dotnet", *args], input=data, capture_output=True, timeout=120)
    if result.returncode:
        raise RuntimeError((args, result.returncode, result.stderr[:800]))
    return result.stdout


def serve(plan, route, rows, scalar=False):
    requests = [dict(id=str(i), entry=route, args=[str(arg)]) for i, (arg, _, _) in enumerate(rows)]
    payload = b"".join(json.dumps(r).encode() + b"\n" for r in requests)
    flags = ["--scalar", route] if scalar else []
    for mode in (["--checked"], ["--workers", "2"]):
        pending = {str(i): dict(id=str(i), value=value, failure=failure, calls=[], publication=None)
                   for i, (_, value, failure) in enumerate(rows)}
        replies = run(HOST, "--serve", plan, *flags, *mode, data=payload)
        for line in replies.splitlines():
            reply = json.loads(line)
            expected = pending.pop(reply["id"], None)
            if reply != expected:
                raise AssertionError((plan.name, mode, expected, reply))
        if pending:
            raise AssertionError((plan.name, mode, "missing", pending))
    return 2 * len(rows)


def check(work):
    def save(name, data):
        file = work / name
        file.write_bytes(data)
        return file

    def source(name, data):
        save(name + ".json", json.dumps(dict(schema="give.project.v3", source=name)).encode())
        return save(name, data)

    def copy(relative):
        file = EXPERIMENTS / relative
        return source(file.name, file.read_bytes())

    def pin(name, data):
        return [save(name + ".module", data), sha256(data).hexdigest()]

    def pack(name, files, dependencies=()):
        return pin(name, run(LIB, "pack", *dependencies, name, *files))

    def compare(route, client, module, rows, files=None, dependencies=(), package_hash=None):
        sealed = run(LIB, "package", "--module", *module, *dependencies, "--entry", route, client)
        count = 0
        if files is not None:
            direct = run(LIB, "package", "--entry", route, *files, client)
            if direct != sealed:
                raise AssertionError((route, "source and pinned packages differ"))
            count += serve(save(route + ".source.json", direct), route, rows)
        if package_hash and sha256(sealed).hexdigest() != package_hash:
            raise AssertionError((route, "archived package changed"))
        count += serve(save(route + ".sealed.json", sealed), route, rows)
        linked = run(LIB, "link", *dependencies, *module, client)
        return count + serve(save(route + ".linked.json", linked), route, rows, scalar=True)

    # Exercise the same string[] behind a pinned dependency and in the caller.
    chars = [copy("TypesBcl/Characters/" + name) for name in ("Characters.gv", "Search.gv")]
    characters = pack("Give.Characters", chars)
    dependencies = ["--module", *characters]
    paths = copy("IncursaCompatibility/VirtualPath.gv")
    module = pack("Incursa.Paths", [paths], dependencies)
    main = b"public string main(string n) { return Inspect(Parse(n)).extension; }\n"
    client = source("FileExt.gv", b"namespace FileExt;\nimport Incursa.Paths;\n" + main)
    cases = [("", "", None), ("/", "", None), (" .hidden", ".hidden", None),
             ("a./b.", "", None), (" / spaced / 🎸.tar.gz // ", ".gz", None),
             ("x/notes.md", ".md", None), ("x/file.é", ".é", None), (" /x/ file.txt\u2003 ", ".txt", None)]
    count = compare("FileExt.main", client, module, cases, [*chars, paths], dependencies)
    app = source("AppPaths.gv", paths.read_bytes() + b"\n" + main)
    count += compare("Incursa.Paths.main", app, characters, cases, chars)

    journal = [copy("CollectionContracts/" + name) for name in ("Receipts.gv", "Journal.gv")]
    bill = source("Bill.gv", b"""namespace Bill;
import Receipts;
public int main(int n) { return Posted(n, 2); }
""")
    count += compare("Bill.main", bill, pack("Receipts", journal),
                     [(0, "0", None), (1, "11", None), (2, "32", None), (3, None, "Contract")], journal)

    samples = [copy("ArrayExamples/Samples.gv")]
    previous = source("Previous.gv", b"""namespace Previous;
import Samples;
public int main(int n) { return FromEnd(n); }
""")
    count += compare("Previous.main", previous, pack("Samples", samples),
                     [(0, None, "Bounds"), (1, "11", None), (2, "9", None), (3, "0", None),
                      (4, None, "Bounds"), (-1, None, "Bounds")], samples)

    # The v14 writer's exact bytes are independent of the installed compiler.
    archive = (b'{"schema":"give.module.v14","name":"Lib","sources":["namespace Lib;'
               b'private record Row{int hidden;int key;}public int Inspect(int n){'
               b'var rows=Append(Row[](),Row(10/n,7));return Count(rows);}"],"types":[],'
               b'"exports":[{"name":"Inspect","result":"int","constant":false,'
               b'"parameters":[{"name":"n","type":"int"}]}]}')
    old = pin("Lib.v14", archive)
    if old[1] != "d8873d63442d69e640def5205dae275eab85b74c490fca0a47ca8f6cdb86ee32":
        raise AssertionError("Unexpected array archive")
    current = [source("Lib.gv", json.loads(archive)["sources"][0].encode())]
    caller = source("Client.gv", b"namespace Client;import Lib;public int main(int n){return Inspect(n);}")
    count += compare("Client.main", caller, pack("Lib", current), [(0, "1", None), (1, "1", None)], current)
    count += compare("Client.main", caller, old, [(0, None, "DivisionByZero"), (1, "1", None)],
                     package_hash="d93c4d92006f1a32fe76e2c03b7cc9c1b62ac9cb60dd367f86700e3da2dc627f")

    # Both scopes own a private Row. Only the archived Count demands the hidden field.
    mixed = source("Mixed.gv", b"""namespace Mixed;
import Lib;
private record Row { int hidden; int key; }
public int main(int n) {
    var rows = Append(Row[](), Row(10 / (n - 1), 7));
    return Count(rows) + Inspect(n);
}
""")
    count += compare("Mixed.main", mixed, old, [(0, None, "DivisionByZero"), (1, "2", None), (2, "2", None)])
    return count


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        print("PASS private arrays in scalar links and packages,", check(Path(directory)), "replies")
