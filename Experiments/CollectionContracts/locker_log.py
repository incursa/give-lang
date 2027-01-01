# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build Library, RequestHost and RecordRunner in Release, then run this file."""
from hashlib import sha256
import json
from pathlib import Path
import re
from tempfile import TemporaryDirectory

from check import HERE, LIB, execute, require
from picks import LABELS_PIN
from readings import replay
from shipping import RUNNER


def positions(values, visits):
    for i in range(-1, len(values) + 1):
        if 0 <= i < len(values):
            yield "Desk.main", [str(i)], visits[i], values[i], None
        else:
            yield "Desk.main", [str(i)], 0, None, "Bounds"


def verify(folder, plans, rows):
    package, linked = folder / "desk.package", folder / "desk.plan"
    package.write_bytes(plans[0])
    linked.write_bytes(plans[1])
    count = replay(package, rows)
    if json.loads(plans[1])["schema"] != "give.transform.v1":
        return count + replay(linked, rows, "--scalar", "Desk.main")
    for _, (arg,), _, value, failure in rows:
        if failure:
            result = execute(RUNNER, "--transform-outcome", linked, "-", data=arg.encode())
            require(json.loads(result) == {"failure": failure}, (arg, result))
        else:
            result = execute(RUNNER, linked, "-", data=arg.encode())
            require(json.loads(result) == value, (arg, result))
    return count + len(rows)


def check(folder):
    def stage(name, text):
        path = folder / name
        path.write_text(text, encoding="utf-8")
        path.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=name)))
        return path

    def application(name, library, file):
        source = stage(file, (HERE / file).read_text(encoding="utf-8"))
        body = execute(LIB, "pack", library, source)
        if library == "Labels":
            require(sha256(body).hexdigest() == LABELS_PIN, "Labels changed")
        lib = folder / (library + ".module")
        lib.write_bytes(body)
        dep = ["--module", lib, sha256(body).hexdigest()]
        desk = stage("Desk.gv", f"namespace Desk; import {name}; public string main(int position) "
                     "{ return Inspect(position); }\n")
        entry = ["--entry", "Desk.main"]

        def compile_service(text, reject=None):
            service = stage(name + ".gv", text)
            direct = execute(LIB, "package", *entry, source, service, desk, reject=reject)
            data = execute(LIB, "pack", *dep, name, service, reject=reject)
            if reject:
                return
            require(json.loads(data)["schema"] == "give.module.v34", "array service schema")
            module = folder / (name + ".module")
            module.write_bytes(data)
            partner = [module, sha256(data).hexdigest()]
            pinned = execute(LIB, "package", *dep, *entry, service, desk)
            sealed = execute(LIB, "package", *dep, "--module", *partner, *entry, desk)
            require(direct == pinned == sealed, "pinned service changed package")
            return direct, execute(LIB, "link", *dep, *partner, desk)

        return compile_service

    logs = application("Lockers", "Labels", "LabelBatch.gv")
    original = (HERE / "LockerLog.gv").read_text(encoding="utf-8")
    inferred = re.sub(r"(ReadAt|Push)<(int|string)>", r"\1", original)
    typed = inferred.replace("var units =", "Log<int> units =").replace("var names =", "Log<string> names =")
    current = logs(original)
    require(current == logs(inferred) == logs(typed), "inferred or typed receiver changed plans")

    # Before Log<T>, each caller allocated and indexed the two columns directly.
    raw = inferred[:inferred.index("private record")] + inferred[inferred.index("public string Inspect"):]
    raw = (raw.replace("Begin<int>()", "Lookup<int>[]()").replace("Begin<string>()", "Lookup<string>[]()")
           .replace("Push(", "Append(").replace("ReadAt(units, position)", "units[position]")
           .replace("ReadAt(names, position)", "names[position]"))
    previous = logs(raw)
    require(sha256(previous[0]).hexdigest() == "5a79b81b8bd0f6847da7ac148efa6470facd8600d4fca9193fa411c47834d2d8",
            "previous direct package changed")
    require(sha256(previous[1]).hexdigest() == "d1b60ed7d23b9c82af8daedb86c4e22116aaf435c4f721a244b2c20aa6cd5318",
            "previous direct link changed")
    # A missing stock reading leaves all three label lookups dormant.
    rows = list(positions(["[] x0", "missing", "untagged x2"], [12, 6, 12]))
    count = verify(folder, previous, rows) + verify(folder, current, rows)
    logs(original.replace("history.items, reading", "history.items, reading.value"), "GV2082")
    logs(original.replace("Begin<int>()", "Begin()"), "GV2084")
    logs(original.replace("Latest(totals, 1, 0)", 'Latest(tags, 1, "")'), "MS3058")

    moves = application("LockerMoves", "Keys", "LockerKeys.gv")
    code = (HERE / "LockerMoves.gv").read_text(encoding="utf-8")
    paired = moves(code)
    explicit = code.replace("Post(", "Post<int, int>(").replace("EntryAt(", "EntryAt<int, int>(")
    require(paired == moves(explicit), "pair inference changed plans")
    count += verify(folder, paired, list(positions(["4 -> 9", "9 -> 3"], [0, 0])))
    # A reversed open mapping is invalid even if the only caller uses two integers.
    moves(code.replace("(key, value)", "(value, key)"), "GV2082")
    moves(code.replace("Mapping<K, V>[] items;", "Mapping<V, K>[] items;"), "GV2085")
    print("PASS locker logs", count, "replies, ten rejections")


if __name__ == "__main__":
    with TemporaryDirectory() as folder:
        check(Path(folder))
