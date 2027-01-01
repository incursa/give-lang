# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare generic last-successful readings with ordinary, specialized loops."""
from hashlib import sha256
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from check import HERE, LIB, execute, require
from picks import LABELS_PIN
from readings import replay
from shipping import RUNNER


def requests(reversed_polls=False):
    # A miss contributes a visit but cannot replace an earlier reading.
    polls = [{4: (8, "tray"), 7: (3, "鍵")}, {4: (0, "")}, {}]
    if reversed_polls:
        polls[0], polls[1] = polls[1], polls[0]
    for key in (4, 7, 8):
        count, name = -1, "unknown"
        for poll in polls:
            if key in poll:
                count, name = poll[key]
        visits = 2 * (sum(map(len, polls)) + len(polls))
        yield "Desk.main", [str(key)], visits, f"[{name}] x{count}", None


def specialized(text):
    start = text.index("private T LastFound<T>")
    end = text.index("// A poll")
    body = text[start:end]
    concrete = ""
    for kind in ("int", "string"):
        concrete += (body.replace("LastFound<T>", "Last" + kind).replace(" T ", f" {kind} ")
                     .replace("Log<T>", f"Log<{kind}>"))
    return (text[:start] + concrete + text[end:].replace("LastFound<int>", "Lastint")
            .replace("LastFound<string>", "Laststring"))


def check(folder):
    def stage(name, text):
        path = folder / name
        path.write_text(text, encoding="utf-8")
        path.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=name)))
        return path

    owner = (HERE / "LabelBatch.gv").read_text(encoding="utf-8")
    labels = stage("LabelBatch.gv", owner)
    lib = folder / "Labels.module"
    lib.write_bytes(execute(LIB, "pack", "Labels", labels))
    require(sha256(lib.read_bytes()).hexdigest() == LABELS_PIN, "Labels changed")
    deps = ["--module", lib, LABELS_PIN]
    desk = stage("Desk.gv", "namespace Desk; import BinReadings; public string main(int bin) { return Summary(bin); }\n")
    entry = ["--entry", "Desk.main"]

    def plans(text, reject=None):
        source = stage("LastReading.gv", text)
        direct = execute(LIB, "package", *entry, labels, source, desk, reject=reject)
        data = execute(LIB, "pack", *deps, "BinReadings", source, reject=reject)
        if reject:
            return
        module = folder / "BinReadings.module"
        module.write_bytes(data)
        participant = [module, sha256(data).hexdigest()]
        pinned = execute(LIB, "package", *deps, *entry, source, desk)
        sealed = execute(LIB, "package", *deps, "--module", *participant, *entry, desk)
        require(direct == pinned == sealed, "last-reading packages differ")
        return sealed, execute(LIB, "link", *deps, *participant, desk)

    def verify(models, cases):
        retained, linked = folder / "desk.package", folder / "desk.plan"
        retained.write_bytes(models[0])
        linked.write_bytes(models[1])
        replies = replay(retained, cases)
        for _, (arg,), _, value, _ in cases:
            out = execute(RUNNER, linked, "-", data=arg.encode())
            require(json.loads(out) == value, (arg, out))
        return replies + len(cases)

    original = (HERE / "LastReading.gv").read_text(encoding="utf-8")
    previous = plans(specialized(original))
    require(sha256(previous[0]).hexdigest() == "8afb5f4ff45504af8e50e6c9af3ae90d7fa8944d5837822f228c65e3c8744e17",
            "plain foreach package changed")
    require(sha256(previous[1]).hexdigest() == "b5e2f0d920381d145654403349703ad849952082afdf36a2efd828d6bd8516d2",
            "plain foreach link changed")
    replies = verify(previous, list(requests()))
    current = plans(original)
    inferred = original.replace("LastFound<int>(", "LastFound(").replace("LastFound<string>(", "LastFound(")
    typed = inferred.replace("var countLog =", "Log<int> countLog =").replace("var nameLog =", "Log<string> nameLog =")
    require(current == plans(inferred) == plans(typed), "inference changed foreach plans")
    replies += verify(current, list(requests()))

    # Exchanging the two valid polls must change both fields for bin 4.
    swapped = (original.replace("Latest(first", "Latest(earlier")
               .replace("Latest(next", "Latest(first").replace("Latest(earlier", "Latest(next"))
    replies += verify(plans(swapped), list(requests(reversed_polls=True)))

    # No readings means no visits, even though the unselected totals are in scope.
    empty = original.replace("countLog, -1", "Log<int>(Lookup<int>[]()), -1").replace(
        'nameLog, "unknown"', 'Log<string>(Lookup<string>[]()), "unknown"')
    replies += verify(plans(empty), [("Desk.main", ["4"], 0, "[unknown] x-1", None)])
    plans(original.replace("last = row.value", "last = row.found"), "GV2082")
    # No external Lookup or Log construction here. Each rejection is from
    # reading private storage in the helper, even before it is specialized.
    record = "private record Log<T> { private Lookup<T>[] items; }"
    helper = original[:original.index("// A poll")] + 'public string Summary(int bin) { return "ok"; }\n'
    external = helper.replace(record, "")
    for declaration, caller, reject in [
        (owner + "\npublic record Log<T> { Lookup<T>[] items; }\n", external, None),
        (owner + "\npublic record Log<T> { private Lookup<T>[] items; }\n", external, "GV2090"),
        (owner.replace("bool found;", "private bool found;", 1), helper, "GV2090"),
        (owner.replace("T value;", "private T value;", 1), helper, "GV2090"),
    ]:
        labels.write_text(declaration, encoding="utf-8")
        data = execute(LIB, "pack", "Labels", labels)
        lib.write_bytes(data)
        deps = ["--module", lib, sha256(data).hexdigest()]
        plans(caller, reject)
    print("PASS last reading", replies, "replies, eight rejections")


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        check(Path(directory))
