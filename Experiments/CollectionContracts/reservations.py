# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise a private generic helper from its sibling file and check the import boundary."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from check import HERE, LIB, execute, require
from readings import replay

EXPLICIT_PIN = "81812100bd131e4d57d51b5804e97a3cca4901973483bd09782b5b2e76b3b98c"
INFERRED_PIN = "411b6ba1c52ab650d20623ceb6043d20d41a0e76884b722d667e345bf12e1a9c"


def requests(scalar):
    for slot, units, empty in [
        (0, 3, False), (1, 2, False), (1, 0, False), (2, 0, False),
        (0, -1, False), (1, 9, False), (2, 1, False), (-1, 1, False),
        (3, 1, False), (0, 0, True), (1, 2, True),
    ]:
        fields = dict(slot=str(slot), units=str(units), empty=empty)
        args = [dict(type="Request", fields=fields)] if scalar else list(fields.values())
        entry = "Desk.main" if scalar else "Desk.Book"
        stock = [] if empty else [("", 3), ("box", 8), ("袋", 0)]
        if not 0 <= slot < len(stock):
            yield entry, args, 0, "missing", None
            continue
        name, available = stock[slot]
        if not 0 <= units <= available:
            yield entry, args, 0, None, "Contract"
            continue
        remaining = available - units
        stock[slot] = (name, remaining)
        total = sum(balance for _, balance in stock)
        yield entry, args, len(stock), f"[{name}] {available} to {remaining}, {total} total", None


def check(folder, before):
    def stage(name):
        path = folder / name
        path.write_bytes((HERE / name).read_bytes())
        (folder / (name + ".json")).write_text(json.dumps(dict(schema="give.project.v3", source=name)))
        return path

    slots, stock, desk = map(stage, ("StockSlots.gv", "Reservations.gv", "StockDesk.gv"))
    module = folder / "Inventory.module"
    entry = ["--entry", "Desk.Book"]

    def plans(schema):
        packed = execute(LIB, "pack", "Inventory", slots, stock)
        require(packed == execute(LIB, "pack", "Inventory", stock, slots), "file order changed Inventory pin")
        require(json.loads(packed)["schema"] == schema, ("unexpected Inventory version", schema))
        module.write_bytes(packed)
        pin = sha256(packed).hexdigest()
        if schema == "give.module.v27":
            require(pin == EXPLICIT_PIN, "explicit Inventory pin changed")
        else:
            require(pin == INFERRED_PIN, "inferred Inventory pin changed")
        direct = execute(LIB, "package", *entry, stock, slots, desk)
        sealed = execute(LIB, "package", "--module", module, pin, *entry, desk)
        require(direct == sealed, "source and pinned reservation packages differ")
        return sealed, execute(LIB, "link", module, pin, desk)

    shorter = stock.read_text(encoding="utf-8")
    explicit = shorter
    for call, typed in (("AtOr(names", "AtOr<string>(names"),
                        ("AtOr(stock", "AtOr<int>(stock"),
                        ("Edit(stock", "Edit<int>(stock")):
        require(explicit.count(call) == 1, call)
        explicit = explicit.replace(call, typed)
    stock.write_text(explicit, encoding="utf-8")
    compiled = plans("give.module.v27")
    stock.write_text(shorter, encoding="utf-8")
    if before:
        execute(LIB, "pack", "Inventory", slots, stock, reject="GV2084")
        execute(LIB, "package", *entry, slots, stock, desk, reject="GV2084")
        stock.write_text(explicit, encoding="utf-8")
    else:
        require(plans("give.module.v31") == compiled, "peer inference changed package or scalar bytes")

    package, scalar = folder / "Desk.package", folder / "Desk.scalar"
    package.write_bytes(compiled[0])
    scalar.write_bytes(compiled[1])
    count = replay(package, requests(False)) + replay(scalar, requests(True), "--scalar", "Desk.main")

    # A direct import exposes Reserve, never the helpers. A client can still own its own AtOr.
    pin = sha256(module.read_bytes()).hexdigest()
    header = "namespace Desk;\nimport Inventory;\n"
    desk.write_text(header + "public int main(int n) { return AtOr(int[](), n, 0); }\n")
    execute(LIB, "package", "--entry", "Desk.main", slots, stock, desk, reject="MS5106")
    execute(LIB, "package", "--module", module, pin, "--entry", "Desk.main", desk, reject="MS5106")
    execute(LIB, "link", module, pin, desk, reject="MS5106")
    desk.write_text(header + "private int AtOr(int n) { return n; }\n"
                    "public string main(int n) { return Reserve(AtOr(n), 0, false); }\n")
    scalar.write_bytes(execute(LIB, "link", module, pin, desk))
    count += replay(scalar, [("Desk.main", ["1"], 3, "[box] 8 to 8, 11 total", None)], "--scalar", "Desk.main")
    print("PASS Inventory", "explicit control" if before else "peer inference", count, "replies, private scope", pin)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--before", action="store_true", help="reproduce GV2084 before sibling inference")
    args = parser.parse_args()
    with TemporaryDirectory() as directory:
        check(Path(directory), args.before)
