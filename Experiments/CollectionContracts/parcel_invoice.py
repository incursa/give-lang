# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run after Release builds of Library, RequestHost and RecordRunner."""
from hashlib import sha256
import json
from pathlib import Path
import re
from tempfile import TemporaryDirectory

from check import DICT, HERE, LIB, execute, require
from readings import replay
from shipping import PIN, RUNNER, rates


def invoices(scalar):
    # Use the shipping caller's known quotes. Its -1 means the method is unpriced.
    prices = {key: int(price) for _, (key,), _, price, _ in rates() if int(price) >= 0}
    maximum = 2147483647
    for methods, opening, strict in [
        ((), maximum, True),
        ((), -1, False),
        (("pickup",) * 3, 5, True),
        (("local",) * 3, 0, False),
        (("pickup", "local", "local"), 50, True),
        (("pickup", "", "pickup"), 0, False),
        (("LOCAL", "LOCAL", "local"), 0, False),
        (("LOCAL", "LOCAL", "local"), 0, True),
        (("🚲",) * 3, 0, False),
        (("local", "pickup", "local"), maximum - 950, True),
        (("local", "pickup", "local"), maximum - 949, True),
        (("local",) * 3, maximum, False),
    ]:
        first, second, third = methods or ("local", "local", "local")
        query = dict(first=first, second=second, third=third, opening=str(opening), empty=not methods, strict=strict)
        total = opening + sum(prices.get(key, 0) for key in methods)
        missing = sum(key not in prices for key in methods)
        error = None
        if opening < 0 or (strict and missing):
            error = "Contract"
        elif total > maximum:
            error = "Overflow"
        value = None if error else f"{total} cents, {missing} unquoted"
        # One duplicate check to build the captured table, only if demanded.
        # Each parcel visits its loop body once, then one or both rate keys.
        visits = int(bool(methods)) + sum(2 if key == "pickup" else 3 for key in methods)
        args = [dict(type="Query", fields=query)] if scalar else list(query.values())
        yield "Parcels.main" if scalar else "Parcels.Quote", args, visits, value, error


def check(folder):
    module = folder / "Collections.module"
    packed = execute(LIB, "pack", "Collections", DICT)
    require(sha256(packed).hexdigest() == PIN, "Dictionary pin changed")
    module.write_bytes(packed)
    client = folder / "ParcelInvoice.gv"
    (folder / "ParcelInvoice.gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=client.name)))

    def plans(text):
        client.write_text(text, encoding="utf-8")
        entry = ["--entry", "Parcels.Quote"]
        direct = execute(LIB, "package", *entry, DICT, client)
        sealed = execute(LIB, "package", "--module", module, PIN, *entry, client)
        require(direct == sealed, "source and pinned packages differ")
        return sealed, execute(LIB, "link", module, PIN, client)

    inferred = (HERE / client.name).read_text(encoding="utf-8")
    explicit, count = re.subn(r"\b(Add|GetOr)\(", r"\1<string, int>(", inferred)
    require(count == 3, "expected two additions and one loop lookup")
    compiled = plans(inferred)
    require(plans(explicit) == compiled, "inference changed invoice plans")
    require(plans(explicit.replace("string", "text")) == compiled, "string alias changed invoice plans")
    package, scalar = folder / "Parcels.package", folder / "Parcels.scalar"
    package.write_bytes(compiled[0])
    scalar.write_bytes(compiled[1])
    replies = replay(package, invoices(False)) + replay(scalar, invoices(True), "--scalar", "Parcels.main")
    for _, (query,), _, expected, error in invoices(True):
        if error is None:
            actual = json.loads(execute(RUNNER, scalar, "-", data=json.dumps(query).encode()))
            require(actual == expected, (query, expected, actual))
    print("PASS Parcels", replies, "replies, standalone invoices and explicit pair parity")


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        check(Path(directory))
