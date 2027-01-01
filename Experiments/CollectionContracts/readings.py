# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise owner-only Journals. Use --before-privacy with the fixed-field-only compiler."""
import argparse
from collections import defaultdict
from hashlib import sha256
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from check import HERE, HOST, LIB, execute, require

PUBLIC_PIN = "8d869231f09187792d460bed08b7f7fff818b4f3301aa6992fbba6a99f848eff"


def temperature(scalar):
    for empty in (False, True):
        for correction, degrees in ((0, 10), (1, -2147483648), (2, 0), (2, 2147483647), (-1, 2), (3, 0)):
            for station in (0, 4, 5):
                query = dict(station=str(station), correction=str(correction), degrees=str(degrees), empty=empty)
                entry = "Board.main" if scalar else "Board.Temperature"
                args = [dict(type="Query", fields=query)] if scalar else list(query.values())
                readings = [] if empty else [(4, -3), (0, 0), (4, 9)]
                if readings:
                    if not 0 <= correction < len(readings):
                        yield entry, args, 0, None, "Bounds"
                        continue
                    readings[correction] = (readings[correction][0], degrees)
                latest = {key: f"#{i} {value} C" for i, (key, value) in enumerate(readings, 1)}
                yield entry, args, len(readings), latest.get(station, "missing"), None


def board():
    yield from temperature(False)
    for changed, text in ((4, ""), (-1, "🌨"), (0, "missing"), (2147483647, "freeze")):
        readings = [(4, "wind"), (-1, ""), (changed, text)]
        latest = {key: f"#{i} [{value}]" for i, (key, value) in enumerate(readings, 1)}
        for station in (4, -1, 0, 2147483647):
            args = [str(station), str(changed), text]
            yield "Board.Advisory", args, len(readings), latest.get(station, "missing"), None


def replay(path, cases, *flags):
    groups = defaultdict(list)
    for entry, args, visits, value, failure in cases:
        groups[visits].append((entry, args, value, failure))
        if visits:
            groups[visits - 1].append((entry, args, None, "IterationLimit"))
    for limit, batch in groups.items():
        requests = [dict(id=str(i), entry=row[0], args=row[1]) for i, row in enumerate(batch)]
        data = "".join(json.dumps(row) + "\n" for row in requests).encode()
        for mode in (["--checked"], ["--workers", "2"]):
            replies = execute(HOST, "--serve", path, *flags, *mode, "--iteration-limit", str(limit), data=data)
            pending = {str(i): dict(id=str(i), value=v, failure=f, calls=[], publication=None)
                       for i, (_, _, v, f) in enumerate(batch)}
            for line in replies.splitlines():
                result = json.loads(line)
                key = result["id"]
                expected = pending.pop(key)
                if expected["failure"] == "IterationLimit":
                    require(result.pop("detail", ""), result)
                require(result == expected, (mode, limit, requests[int(key)], expected, result))
            require(not pending, pending)
    return 2 * sum(map(len, groups.values()))


def check(folder, before_privacy):
    def save(name, data):
        path = folder / name
        path.write_bytes(data)
        return path

    def source(name, text):
        save(name + ".json", json.dumps(dict(schema="give.project.v3", source=name)).encode())
        return save(name, text.encode())

    code = (HERE / "Readings.gv").read_text(encoding="utf-8")
    library = source("Readings.gv", code)
    client = source("StationBoard.gv", (HERE / "StationBoard.gv").read_text(encoding="utf-8"))
    if before_privacy:
        execute(LIB, "pack", "Readings", library, reject="MS2001")
    # The earlier public control must keep its pin after adding privacy support.
    require(code.count("private ") == 2, "unexpected private declarations")
    library.write_text(code.replace("private ", ""), encoding="utf-8")
    packed = execute(LIB, "pack", "Readings", library)
    require(sha256(packed).hexdigest() == PUBLIC_PIN, "public control changed")
    if not before_privacy:
        library.write_text(code, encoding="utf-8")
        packed = execute(LIB, "pack", "Readings", library)
    surface = json.loads(packed)
    require(surface["schema"] == "give.module.v29", surface["schema"])
    flags = {(t["name"], f["name"]): f["isPrivate"] for t in surface["types"]
             for f in t["fields"] if "isPrivate" in f}
    expected = {} if before_privacy else {("Journal", "keys"): True, ("Journal", "values"): True}
    require(flags == expected, flags)
    module = save("Readings.module", packed)
    pin = sha256(packed).hexdigest()
    entries = ["--entry", "Board.Temperature", "--entry", "Board.Advisory"]
    direct = execute(LIB, "package", *entries, library, client)
    sealed = execute(LIB, "package", "--module", module, pin, *entries, client)
    require(direct == sealed, "source and pinned Readings packages differ")
    linked = execute(LIB, "link", module, pin, client)
    count = replay(save("board.package", sealed), board())
    count += replay(save("board.scalar", linked), temperature(True), "--scalar", "Board.main")

    # Check each leak independently. The constructor case cannot project a private field.
    for body in (
        "var rows = Log<int>(Start<int>(), 3, input); return rows.keys[0];",
        "var rows = Log<int>(Start<int>(), 3, input); return rows.values[0];",
        "var rows = Journal<int>(Append(int[](), input), int[]()); return Latest<int>(rows, 3, 0).value;",
    ):
        foreign = source("Foreign.gv", "namespace Foreign;\nimport Readings;\npublic int main(int input) { " + body + " }\n")
        refusal = None if before_privacy else "GV2090"
        execute(LIB, "package", "--entry", "Foreign.main", library, foreign, reject=refusal)
        execute(LIB, "package", "--module", module, pin, "--entry", "Foreign.main", foreign, reject=refusal)
        execute(LIB, "link", module, pin, foreign, reject=refusal)
    print("PASS", "public control" if before_privacy else "owner-only", count,
          "replies and 9 visibility checks", surface["schema"], pin)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--before-privacy", action="store_true")
    with TemporaryDirectory() as tmp:
        check(Path(tmp), parser.parse_args().before_privacy)
