# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""After building Library and RequestHost, run python3 -B Experiments/CollectionContracts/receipt.py."""
from hashlib import sha256
from collections import defaultdict
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

from check import HERE, HOST, LIB, ROOT, execute, require

RECEIPTS = HERE / "Receipts.gv"
# Each tuple gives the required visits, inputs, answer and classified fault.
JOURNAL = {
    "Receipts.Posted": [
        (0, [0, 0], 0, None),
        (1, [1, 1], 11, None),
        (3, [3, 3], 63, None),
        (3, [3, 2], None, "Contract"),
    ]
}
CARRY = {
    "Carry.Total": [(0, [0], 0, None), (1, [1], 2, None), (3, [3], 6, None)],
    "Carry.Lines": [(0, [0], "", None), (3, [3], "[Z=2][Z=2][Z=2]", None)],
    "Transfers.Prefix": [
        (0, [0, 1], "0/0/", None),
        (1, [1, 0], "0/0/", None),
        (3, [5, 2], "0/3/[A=1][A=2]", None),
        (4, [4, 9], "0/6/[A=1][A=2][A=3]", None),
    ],
    # A complete row costs one outer visit plus three inner ones.
    "Transfers.Nested": [
        (0, [0, 0], 0, None),
        (4, [1, 0], 3, None),
        (6, [3, 0], 4, None),
        (7, [3, 1], 6, None),
        (8, [3, 2], None, "DivisionByZero"),
    ],
    "Transfers.Guarded": [
        (0, [0, 0], 0, None),
        (3, [3, 3], 6, None),
        (3, [3, 2], None, "Contract"),
    ],
    "Transfers.Project": [
        (0, [0, True], 0, None),
        (3, [3, False], 3, None),
        (3, [3, True], None, "DivisionByZero"),
    ],
    "Transfers.Overwrite": [
        (0, [0], None, "DivisionByZero"),
        (1, [1], 1, None),
        (4, [4], 4, None),
    ],
}


def exercise(package, cases):
    batches = defaultdict(list)
    for entry, rows in cases.items():
        for visits, args, result, failure in rows:
            batches[visits].append((entry, args, result, failure))
            if visits:
                batches[visits - 1].append((entry, args, None, "IterationLimit"))
    for mode in (["--checked"], []):
        for limit, batch in sorted(batches.items()):
            requests = []
            expected = {}
            for entry, args, value, fault in batch:
                key = str(len(expected))
                wire = [v if isinstance(v, bool) else str(v) for v in args]
                requests.append(json.dumps(dict(id=key, entry=entry, args=wire)))
                expected[key] = dict(id=key, value=None if fault else str(value), failure=fault,
                                     calls=[], publication=None)
            data = ("\n".join(requests) + "\n").encode()
            out = execute(HOST, "--serve", package, "--iteration-limit", str(limit), *mode, data=data)
            for line in out.splitlines():
                actual = json.loads(line)
                key = actual["id"]
                want = expected.pop(key)
                if want["failure"] == "IterationLimit":
                    require(actual.pop("detail", ""), actual)
                require(actual == want, (mode, limit, requests[int(key)], want, actual))
            require(not expected, ("missing", expected))
        print("PASS", "checked" if mode else "prepared", sum(map(len, batches.values())), "replies")


def refuse(folder, library):
    file = folder / "Invalid.gv"
    wrong = """private record Other {string lines; int total;}
        public int Bad(int n) {
            var r=Receipt("",n);
            for(var i=0;i<n;i++){r=Other("",i);}
            return r.total;
        }"""
    changed = """public int Bad(int n) {
        var r=Receipt("",n);
        for(var i=0;i<r.total;i++){r=Receipt("",i);}
        return r.total;
    }"""
    parameter = """private int Bad(Receipt r) {
        for(var i=0;i<2;i++){r=Receipt("",i);}
        return r.total;
    }
    public int Run(int n){return Bad(Receipt("",n));}"""
    nested = "public record Outer{Receipt r;} public int Run(int n){return n;}"
    for code, source in [
        ("GV2035", parameter), ("GV4004", nested),
        ("MS3058", wrong), ("GV2034", changed),
    ]:
        file.write_text("namespace Invalid;\nimport Receipts;\n" + source, encoding="utf-8")
        execute(LIB, "package", *library, file, reject=code)
    print("PASS parameter, namespace, nominal type and changing bound controls")


def wrapper(folder, source, library, rule):
    caller = folder / "Wrapper.gv"
    caller.with_suffix(".gv.json").write_text(
        json.dumps(dict(schema="give.project.v3", source=caller.name)), encoding="utf-8")

    def package(body):
        caller.write_text("namespace Wrapper;\nimport Receipts;\n" + body, encoding="utf-8")
        direct = execute(LIB, "package", source, caller)
        require(direct == execute(LIB, "package", *library, caller), "wrapper source/module mismatch")
        return direct

    private = "private record Outer{Receipt r;} "
    if rule is None:
        identity = "public int Run(int n){return n;}"
        plain = package(identity)
        require(json.loads(plain)["schema"] == "give.entries.v1" and package(private + identity) == plain,
                "Dormant private wrapper changed scalar entry")
    used = package(private + 'public int main(int n){return Outer(Receipt("",n)).r.total;}')
    require(json.loads(used)["schema"] == "give.entries.v19", "Missing imported record ownership")
    if rule is None:
        execute(LIB, "link", *library[1:], caller, reject="GV4004")
    model = folder / "wrapper.json"
    model.write_bytes(used)
    maximum = {"total <= 6": 6, "total <= 4": 4}.get(rule)
    rows = []
    for n in (4, 5, 6, 7):
        refused = maximum is not None and n > maximum
        rows.append((0, [n], None if refused else n, "Contract" if refused else None))
    exercise(model, {"Wrapper.main": rows})
    print("PASS private Receipt projection, source and pin", rule or "original")


def imports(folder):
    # The packer needs a sibling project. Keep all edits in the temporary folder.
    source = folder / RECEIPTS.name
    source.with_suffix(".gv.json").write_text(
        json.dumps(dict(schema="give.project.v3", source=source.name)), encoding="utf-8")
    original = RECEIPTS.read_text(encoding="utf-8")
    declaration = "int total;"
    require(original.count(declaration) == 1, "Missing Receipt.total edit site")
    checked = original.replace(declaration, declaration + "\n    requires Within;")
    clients = [HERE / "Carry.gv", HERE / "Transfers.gv"]
    module = folder / "receipts.module.json"
    package = folder / "consumer.json"
    previous = None
    models = set()
    for rule in (None, "total <= 6", "total <= 4", "Length(lines) >= 0"):
        text = original if rule is None else (
            checked + "\nprivate bool Within(string lines, int total) { return " + rule + "; }\n")
        source.write_text(text, encoding="utf-8")
        wire = execute(LIB, "pack", "Receipts", source)
        module.write_bytes(wire)
        pin = sha256(wire).hexdigest()
        if previous:
            stale = subprocess.run(["dotnet", LIB, "package", "--module", module, previous, *clients],
                                   cwd=ROOT, capture_output=True)
            require(stale.returncode == 1 and not stale.stdout and b"incorrect SHA-256 pin" in stale.stderr,
                    ("stale pin", rule, stale.stderr))
        previous = pin
        library = ["--module", module, pin]
        direct = execute(LIB, "package", source, *clients)
        sealed = execute(LIB, "package", *library, *clients)
        require(direct == sealed, ("source/module mismatch", rule))
        digest = sha256(direct).hexdigest()
        require(digest not in models, ("validator edit did not change executable", rule))
        models.add(digest)
        print("PASS source/sealed", rule or "original", "pin", pin, "package", digest)
        package.write_bytes(sealed)
        wrapper(folder, source, library, rule)
        if rule is None:
            exercise(package, CARRY)
            refuse(folder, [RECEIPTS])
            refuse(folder, library)
        else:
            # The same caller and projection now depend on a different private gate.
            capped = rule == "total <= 4"
            reads_text = rule == "Length(lines) >= 0"
            exercise(package, {
                "Carry.Total": [(3, [3], None if capped else 6, "Contract" if capped else None)],
                "Carry.Lines": [(2, [2], "[Z=2][Z=2]", None),
                                (3, [3], None if capped else "[Z=2][Z=2][Z=2]", "Contract" if capped else None)],
                "Transfers.Project": [(3, [3, False], None if reads_text else 3,
                                       "DivisionByZero" if reads_text else None)],
                "Transfers.Overwrite": [(1, [1], 1, None)],
            })


def main():
    with TemporaryDirectory() as tmp:
        folder = Path(tmp)
        # The journal extends Receipts in source. Only the foreign clients use a sealed library.
        package = folder / "journal.json"
        package.write_bytes(execute(LIB, "package", RECEIPTS, HERE / "Journal.gv"))
        exercise(package, JOURNAL)
        imports(folder)


if __name__ == "__main__":
    main()
