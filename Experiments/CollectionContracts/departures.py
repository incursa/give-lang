# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare direct arrays of imported lookups to the earlier one-field row workaround."""
from hashlib import sha256
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from check import HERE, LIB, execute, require
from picks import LABELS_PIN
from readings import replay
from shipping import RUNNER


def requests():
    yield "Desk.Rows", [True], 0, "0", None
    yield "Desk.Rows", [False], 0, "3", None
    # Three lookups each scan two inputs. A missing estimate never demands notices.
    for pos in (-1, 0, 1, 2, 3):
        args = [str(pos)]
        if not 0 <= pos < 3:
            yield "Desk.main", args, 0, None, "Bounds"
            yield "Desk.Sign", args, 0, None, "Bounds"
        else:
            yield "Desk.main", args, 6 if pos == 2 else 12, ["0 min []", "12 min", "no estimate"][pos], None
            yield "Desk.Sign", args, 6, ["", "none", "北口"][pos], None


def wrap(code):
    # Previous syntax required a separate concrete row around each lookup.
    rows = "private record WaitRow { Lookup<int> item; }\nprivate record SignRow { Lookup<string> item; }\n"
    return (code.replace("private record Board", rows + "private record Board")
            .replace("Lookup<int>[]", "WaitRow[]").replace("Lookup<string>[]", "SignRow[]")
            .replace("board.minutes, wait)", "board.minutes, WaitRow(wait))")
            .replace("board.notices, notice)", "board.notices, SignRow(notice))")
            .replace("[position];", "[position].item;"))


def check(folder):
    def stage(name, text):
        file = folder / name
        file.write_text(text, encoding="utf-8")
        file.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=name)))
        return file

    labels = stage("Labels.gv", (HERE / "LabelBatch.gv").read_text(encoding="utf-8"))
    lib = folder / "Labels.module"
    lib.write_bytes(execute(LIB, "pack", "Labels", labels))
    require(sha256(lib.read_bytes()).hexdigest() == LABELS_PIN, "Labels pin changed")
    deps = ["--module", lib, LABELS_PIN]
    desk = stage("Desk.gv", """namespace Desk;
import Departures;
public int Rows(bool empty) { return RowCount(empty); }
public string Sign(int position) { return NoticeAt(position); }
public string main(int position) { return Display(position); }
""")
    entries = ["--entry", "Desk.main", "--entry", "Desk.Rows", "--entry", "Desk.Sign"]

    def plans(code):
        source = stage("Departures.gv", code)
        direct = execute(LIB, "package", *entries, labels, source, desk)
        pinned = execute(LIB, "package", *deps, *entries, source, desk)
        data = execute(LIB, "pack", *deps, "Departures", source)
        require(json.loads(data)["schema"] == "give.module.v34", "nested array dependency schema")
        module = folder / "Departures.module"
        module.write_bytes(data)
        partner = [module, sha256(data).hexdigest()]
        sealed = execute(LIB, "package", "--module", *partner, *deps, *entries, desk)
        require(direct == pinned == sealed, "source and sealed boards differ")
        return sealed, execute(LIB, "link", *deps, *partner, desk)

    def verify(models):
        retained, linked = folder / "board.package", folder / "board.plan"
        retained.write_bytes(models[0])
        linked.write_bytes(models[1])
        count = replay(retained, requests())
        for entry, args, _, value, failure in requests():
            if entry != "Desk.main":
                continue
            payload = args[0].encode()
            if failure:
                result = json.loads(execute(RUNNER, "--transform-outcome", linked, "-", data=payload))
                require(result == {"failure": failure}, (args, result))
            else:
                result = json.loads(execute(RUNNER, linked, "-", data=payload))
                require(result == value, (args, result))
            count += 1
        return count

    original = (HERE / "Departures.gv").read_text(encoding="utf-8")
    prior = plans(wrap(original))
    require(sha256(prior[0]).hexdigest() == "74e33f48848d6be5d8eed70e5a336fbac8b86b7bf06ab2447fbe35b7c786e031",
            "previous wrapped package changed")
    require(sha256(prior[1]).hexdigest() == "667c26f4cc895e7c13f58f1bb00123d91ade19a7cfce5ca54c89b4059c3ee4b8",
            "previous wrapped link changed")
    current = plans(original)
    require(current == plans(original.replace("string", "text")), "text alias changed array plans")
    count = verify(prior) + verify(current)

    def refuse(code, error):
        source = stage("Invalid.gv", code)
        execute(LIB, "package", *entries, labels, source, desk, reject=error)
        execute(LIB, "pack", *deps, "Departures", source, reject=error)

    refuse(original.replace("board.minutes, wait", "board.minutes, notice"), "MS5108")
    refuse(original.replace("Lookup<int>[](),", "Lookup<string>[](),"), "MS5108")

    # A Batch may own arrays. Post still supplies a Lookup, so the
    # actual mismatch is now at the value passed to Append.
    refuse(original.replace("Lookup<int>[]", "Batch<int>[]"), "MS5108")

    # Making Lookup.value private must also hide it when read through a column.
    restricted = labels.read_text(encoding="utf-8").replace("bool found; T value;", "bool found; private T value;", 1)
    labels.write_text(restricted, encoding="utf-8")
    data = execute(LIB, "pack", "Labels", labels)
    lib.write_bytes(data)
    deps = ["--module", lib, sha256(data).hexdigest()]
    refuse(original, "GV2090")
    print("PASS departures", count, "replies, eight rejections")


if __name__ == "__main__":
    with TemporaryDirectory() as folder:
        check(Path(folder))
