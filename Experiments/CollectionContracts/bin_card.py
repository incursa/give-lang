# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check a generic caller of the pinned Labels collection, including exact demand."""
from hashlib import sha256
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from check import HERE, LIB, execute, require
from picks import LABELS_PIN
from readings import replay


def cards(entry="Cards.main"):
    readings = [(4, 8), (7, 0), (9, 1), (4, 3)]
    amounts = dict(readings)
    names = {4: "袋", 7: ""}
    for key in (4, 7, 8, 9):
        visits = len(readings)
        value = "missing"
        if key in amounts:
            visits += len(names)
            name = f"[{names[key]}]" if key in names else "unlabelled"
            value = f"{name} x{amounts[key]}"
        yield entry, [str(key)], visits, value, None


def check(folder):
    def stage(name, content=None):
        file = folder / name
        file.write_bytes((HERE / name).read_bytes() if content is None else content.encode())
        (folder / (name + ".json")).write_text(json.dumps(dict(schema="give.project.v3", source=name)))
        return file

    source = stage("LabelBatch.gv")
    client = stage("BinCard.gv")
    lib = folder / "Labels.module"
    lib.write_bytes(execute(LIB, "pack", "Labels", source))
    require(sha256(lib.read_bytes()).hexdigest() == LABELS_PIN, "Labels pin changed")
    entry = ["--entry", "Cards.main"]
    package = folder / "Cards.package"
    plan = folder / "Cards.scalar"
    package.write_bytes(execute(LIB, "package", "--module", lib, LABELS_PIN, *entry, client))
    require(package.read_bytes() == execute(LIB, "package", *entry, source, client), "pin changed package")
    plan.write_bytes(execute(LIB, "link", lib, LABELS_PIN, client))
    replies = replay(package, cards()) + replay(plan, cards(), "--scalar", "Cards.main")
    original = client.read_text(encoding="utf-8")
    explicit = original.replace("ReadCell(quantities", "ReadCell<int>(quantities").replace(
        "ReadCell(tags", "ReadCell<string>(tags")
    require("ReadCell(" not in explicit, "missing explicit calls")
    client.write_text(explicit, encoding="utf-8")
    require(execute(LIB, "package", *entry, source, client) == package.read_bytes(), "inference changed package")
    require(execute(LIB, "link", lib, LABELS_PIN, client) == plan.read_bytes(), "inference changed scalar")

    # A client importing only Cards can use Batch as its own unrelated type.
    # The references inside Index<T> must keep referring to Labels.Batch<T>.
    service = stage("Service.gv", original.replace("string main(", "string Show("))
    desk = stage("Desk.gv", """namespace Desk;
import Cards;
private record Batch<T> { T value; }
public string main(int bin) {
    var request = Batch<int>(bin);
    return Show(request.value);
}
""")
    labels = ["--module", lib, LABELS_PIN]
    module = folder / "Cards.module"
    data = execute(LIB, "pack", *labels, "Cards", service)
    require(json.loads(data)["schema"] == "give.module.v34", "nested field dependency schema")
    module.write_bytes(data)
    partner = [module, sha256(data).hexdigest()]
    public = ["--entry", "Desk.main"]
    direct = execute(LIB, "package", *public, source, service, desk)
    sealed = execute(LIB, "package", "--module", *partner, *labels, *public, desk)
    require(direct == sealed, "pinned service changed package")
    require(execute(LIB, "link", *labels, *partner, desk) == plan.read_bytes(), "nested link changed scalar")
    package.write_bytes(sealed)
    replies += replay(package, cards("Desk.main"))

    # Check erroneous open definitions even if no call ever specializes them.
    for before, after, code in [
        ("Batch<T> rows", "Index<T> rows", "GV2085"),
        ("public string main", "private Cell<T> Bad<T>(Index<T> i) { return Cell<T>(i.rows); }\npublic string main",
         "GV2082"),
        ("key, fallback)", "key, index.rows.values[0])", "GV2090"),
        ("FromColumns(keys, amounts)", "Batch<int>(true, keys, amounts)", "GV2090"),
        ("Index<int>(", "Index<string>(", "MS5108"),
    ]:
        require(original.count(before) == 1, before)
        client.write_text(original.replace(before, after), encoding="utf-8")
        execute(LIB, "package", *entry, source, client, reject=code)
        execute(LIB, "link", lib, LABELS_PIN, client, reject=code)
    print("PASS generic bin card", replies, "replies, ten rejections")


if __name__ == "__main__":
    with TemporaryDirectory() as folder:
        check(Path(folder))
