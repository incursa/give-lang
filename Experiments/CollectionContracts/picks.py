# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare the pick-list service against an independent latest-row oracle."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import re
from tempfile import TemporaryDirectory

from check import HERE, LIB, execute, require
from readings import replay

LABELS_PIN = "3fc7a36104da89f09fa0966e4bfc184735378fd80d932325ee910f8d3bb109a7"


def cases(scalar):
    for revised, name, units in ((4, "🎸", 5), (-1, "", 0)):
        rows = {4: ("rye", 8), 7: ("", 0), revised: (name, units)}
        for number, complete in ((4, True), (7, True), (-1, True), (9, True), (4, False)):
            query = dict(bin=str(number), revised=str(revised), name=name, units=str(units), complete=complete)
            entry = "Depot.main" if scalar else "Depot.Pick"
            args = [dict(type="Query", fields=query)] if scalar else list(query.values())
            if not complete:
                yield entry, args, 0, "incomplete", None
            elif number not in rows:
                yield entry, args, 3, "missing", None
            else:
                label, amount = rows[number]
                yield entry, args, 6, f"{number} [{label}] x{amount}", None


def projection(source, module, client):
    # The second Latest infers string from both Batch<string> and Lookup<string>.value.
    inferred = """namespace Depot;
import Labels;

public string main(int key) {
    var labels = FromColumns(Append(Append(int[](), 0), 1), Append(Append(string[](), "spare"), ""));
    var back = Latest(labels, 0, "");
    var chosen = Latest(labels, key, back.value);
    return chosen.value;
}
"""
    explicit = inferred.replace("FromColumns(", "FromColumns<string>(").replace("Latest(", "Latest<string>(")
    entry = ["--entry", "Depot.main"]

    def plans(text):
        client.write_text(text, encoding="utf-8")
        direct = execute(LIB, "package", *entry, source, client)
        sealed = execute(LIB, "package", "--module", module, LABELS_PIN, *entry, client)
        require(direct == sealed, "fallback source and pinned packages differ")
        return sealed, execute(LIB, "link", module, LABELS_PIN, client)

    package, scalar = plans(inferred)
    require((package, scalar) == plans(explicit), "field inference changed package or scalar bytes")
    # A stored blank wins in two visits. Only a miss demands the two fallback visits.
    cases = [("Depot.main", ["1"], 2, "", None), ("Depot.main", ["2"], 4, "spare", None)]
    path = client.with_suffix(".package")
    path.write_bytes(package)
    replies = replay(path, cases)
    path = client.with_suffix(".scalar")
    path.write_bytes(scalar)
    replies += replay(path, cases, "--scalar", "Depot.main")

    # Only a valid field of the wrong type leaves conflicting evidence for Latest<T>.
    for field, inferred_code, explicit_code in (
        ("labels.values[0]", "GV2090", "GV2090"),
        ("back.found", "GV2084", "MS5108"),
        ("back.missing", "MS5100", "MS5100"),
    ):
        for text, error in ((inferred, inferred_code), (explicit, explicit_code)):
            client.write_text(text.replace("back.value", field), encoding="utf-8")
            execute(LIB, "package", *entry, source, client, reject=error)
            execute(LIB, "link", module, LABELS_PIN, client, reject=error)
    print("PASS Lookup.value", replies, "replies and 12 field rejections")


def check(folder, omit):
    def stage(name):
        file = folder / name
        file.write_bytes((HERE / name).read_bytes())
        (folder / (name + ".json")).write_text(json.dumps(dict(schema="give.project.v3", source=name)))
        return file

    source = stage("LabelBatch.gv")
    client = stage("PickList.gv")
    module = folder / "Labels.module"
    packed = execute(LIB, "pack", "Labels", source)
    require(sha256(packed).hexdigest() == LABELS_PIN, "Labels pin changed")
    module.write_bytes(packed)
    entry = ["--entry", "Depot.Pick"]
    inferred = client.read_text(encoding="utf-8")
    calls = ("FromColumns<string>", "Keys<string>", "FromColumns<int>",
             "Valid<int>", "Latest<string>", "Latest<int>")
    annotated = iter(calls)

    def restore(match):
        spelling = next(annotated)
        require(spelling.startswith(match[1] + "<"), ("unexpected call", match[1]))
        return spelling + "("

    explicit, count = re.subn(r"\b(FromColumns|Keys|Valid|Latest)\(", restore, inferred)
    require(count == len(calls), "expected six inferred calls")

    def plans(text):
        client.write_text(text, encoding="utf-8")
        direct = execute(LIB, "package", *entry, source, client)
        pinned = execute(LIB, "package", "--module", module, LABELS_PIN, *entry, client)
        require(direct == pinned, "source and pinned packages differ")
        return pinned, execute(LIB, "link", module, LABELS_PIN, client)

    baseline = plans(explicit)
    actual = baseline
    if omit:
        for spelling in calls:
            name = spelling.split("<")[0]
            require(plans(explicit.replace(spelling, name)) == baseline, ("changed plans", spelling))
        actual = plans(inferred)
        require(actual == baseline, "all omissions changed package or scalar bytes")
    package = folder / "Depot.package"
    scalar = folder / "Depot.scalar"
    package.write_bytes(actual[0])
    scalar.write_bytes(actual[1])
    replies = replay(package, cases(False)) + replay(scalar, cases(True), "--scalar", "Depot.main")
    print("PASS Depot", "inferred" if omit else "explicit", replies, "replies")
    projection(source, module, client)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--omit", action="store_true", help="compare each omitted type argument and all six together")
    args = parser.parse_args()
    with TemporaryDirectory() as directory:
        check(Path(directory), args.omit)
