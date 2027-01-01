# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build Library, RequestHost and RecordRunner in Release before running this check."""
from hashlib import sha256
import json
from pathlib import Path
import re
from tempfile import TemporaryDirectory

from check import DICT, HERE, LIB, ROOT, execute, require
from readings import replay

PIN = "19ad2b0c0c77354c9975a167c095bd3fbd133abfd2f91c601b9cdbd54174ac72"
RUNNER = ROOT / "Experiments/RecordRunner/bin/Release/net10.0/RecordRunner.dll"


def rates():
    # Adding local visits pickup once. Find stops at the first match.
    for method, visits, cents in [("pickup", 2, 0), ("local", 3, 475), ("LOCAL", 3, -1), ("", 3, -1)]:
        yield "Shipping.main", [method], visits, str(cents), None


def deliveries():
    yield from rates()
    # Arguments, total visits, expected summary and failure. Duplicate checks,
    # replacement and the balance lookup all use insertion order.
    for item, units, create, requested, visits, value, error in [
        ("袋", 3, True, "袋", 6, "3 lines, 3 units", None),
        ("bag", 0, True, "", 4, "3 lines, 0 units", None),
        ("bag", 1, True, "absent", 6, "3 lines, 77 units", None),
        ("", 2, False, "", 4, "2 lines, 2 units", None),
        ("box", 4, False, "box", 7, "2 lines, 12 units", None),
        ("box", 4, False, "", 6, "2 lines, 0 units", None),
        ("", 4, True, "", 2, None, "Contract"),
        ("box", 1, True, "box", 3, None, "Contract"),
        ("bag", 1, False, "bag", 3, None, "Contract"),
        ("bag", -1, True, "bag", 0, None, "Contract"),
        ("box", -1, False, "box", 0, None, "Contract"),
        ("box", 2147483647, False, "box", 7, None, "Overflow"),
        # A miss demands only the keys, leaving the overflowing value unused.
        ("box", 2147483647, False, "absent", 5, "2 lines, 77 units", None),
    ]:
        yield "Shipping.Receive", [item, str(units), create, requested, "77"], visits, value, error


def check(folder):
    module = folder / "Collections.module"
    packed = execute(LIB, "pack", "Collections", DICT)
    require(sha256(packed).hexdigest() == PIN, "Dictionary pin changed")
    module.write_bytes(packed)
    client = folder / "Shipping.gv"
    (folder / "Shipping.gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=client.name)))

    def compile_client(source):
        client.write_text(source, encoding="utf-8")
        entries = ["--entry", "Shipping.main", "--entry", "Shipping.Receive"]
        direct = execute(LIB, "package", *entries, DICT, client)
        sealed = execute(LIB, "package", "--module", module, PIN, *entries, client)
        require(direct == sealed, "source and pinned packages differ")
        return sealed, execute(LIB, "link", module, PIN, client)

    inferred = (HERE / client.name).read_text(encoding="utf-8")
    explicit, count = re.subn(r"\b(Add|Find|ValueAt|GetOr|Replace|Size)\(", r"\1<text, int>(", inferred)
    require(count == 11, "expected eleven inferred dictionary calls")
    plans = compile_client(inferred)
    require(compile_client(explicit) == plans, "inferred pair changed plans")
    require(compile_client(explicit.replace("text", "string")) == plans, "explicit string alias changed plans")
    require(compile_client(inferred.replace("text", "string")) == plans, "inferred string alias changed plans")
    package, scalar = folder / "Shipping.package", folder / "Shipping.scalar"
    package.write_bytes(plans[0])
    scalar.write_bytes(plans[1])
    replies = replay(package, deliveries()) + replay(scalar, rates(), "--scalar", "Shipping.main")
    for _, (method,), _, expected, _ in rates():
        actual = json.loads(execute(RUNNER, scalar, "-", data=method.encode()))
        require(actual == expected, (method, expected, actual))
    print("PASS Shipping", replies, "replies, 4 standalone rates and explicit pair parity")


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        check(Path(directory))
