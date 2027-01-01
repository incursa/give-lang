# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare one-file and sibling-file array storage. Build Library and RequestHost in Release."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from check import HERE, LIB, execute, require
from readings import replay


def adjustments(scalar):
    for index, units in [
        (0, -8), (0, 1), (1, 0), (1, 7), (2, -3), (0, 0),
        (-1, 1), (3, 0), (1, -1), (0, -9), (2, 2147483634), (2, 2147483635),
    ]:
        starting = [8, 0, 13]
        args = [dict(type="Request", fields=dict(index=str(index), units=str(units)))] if scalar else [str(index), str(units)]
        entry = "Desk.main" if scalar else "Desk.Adjust"
        if not 0 <= index < len(starting):
            yield entry, args, 0, None, "Bounds"
            continue
        before = starting[index]
        revised = before + units
        if not 0 <= revised <= 2147483647:
            yield entry, args, 0, None, "Contract" if revised < 0 else "Overflow"
            continue
        yield entry, args, 0, f"Bin {index} [{before} to {revised}], {len(starting)} bins", None


def check(folder, before):
    def stage(name, text):
        file = folder / name
        file.write_text(text, encoding="utf-8")
        (folder / (name + ".json")).write_text(json.dumps(dict(schema="give.project.v3", source=name)))
        return file

    bins, stock = [stage(name, (HERE / name).read_text(encoding="utf-8"))
                   for name in ("WarehouseBins.gv", "WarehouseStock.gv")]
    single = stage("Together.gv", bins.read_text() + stock.read_text().removeprefix("namespace Warehouse;"))
    desk = stage("Desk.gv", """namespace Desk;
import Warehouse;
public string Adjust(int index, int units) { return Stock(index, units); }
public record Request { int index; int units; }
public string main(Request request) { return Adjust(request.index, request.units); }
""")
    entry = ["--entry", "Desk.Adjust"]

    def plans(*files):
        data = execute(LIB, "pack", "Warehouse", *files)
        if len(files) > 1:
            require(data == execute(LIB, "pack", "Warehouse", *reversed(files)), "source order changed pin")
        module = folder / "Warehouse.module"
        module.write_bytes(data)
        pin = sha256(data).hexdigest()
        direct = execute(LIB, "package", *entry, *files, desk)
        pinned = execute(LIB, "package", "--module", module, pin, *entry, desk)
        require(direct == pinned, "source and pinned packages differ")
        linked = execute(LIB, "link", module, pin, desk)
        for call, error in (("Starting", "MS5105"), ("Change(int[](), n, 1)", "MS5106")):
            foreign = stage("Foreign.gv", "namespace Foreign; import Warehouse;\n"
                            f"public int main(int n) {{ return Count({call}); }}\n")
            execute(LIB, "package", "--entry", "Foreign.main", *files, foreign, reject=error)
            execute(LIB, "link", module, pin, foreign, reject=error)
        return pinned, linked

    def verify(compiled):
        package, scalar = folder / "Desk.package", folder / "Desk.scalar"
        package.write_bytes(compiled[0])
        scalar.write_bytes(compiled[1])
        return replay(package, adjustments(False)) + replay(scalar, adjustments(True), "--scalar", "Desk.main")

    compiled = plans(single)
    if before:
        execute(LIB, "pack", "Warehouse", bins, stock, reject="GV2084")
        execute(LIB, "package", *entry, bins, stock, desk, reject="GV2084")
    else:
        split = plans(bins, stock)
        require(split == compiled, "splitting the warehouse changed package or scalar bytes")
        compiled = split
    count = verify(compiled)
    if not before:
        # The caller constructs Row[] directly in the second split. Both the argument
        # and result of Change then cross the file boundary with the original Row type.
        header = "namespace Warehouse;\n"
        helper = """private record Row { int slot; int units; }
private Row[] Change(Row[] current, int index, int units) {
    var old = current[index];
    var revised = old.units + units;
    return ReplaceAt(current, index, Row(old.slot, Require(revised >= 0, revised)));
}
"""
        initial = "private const Row[] Starting = Append(Append(Append(Row[](), Row(0, 8)), Row(1, 0)), Row(2, 13));\n"
        caller = """public string Stock(int index, int units) {
    var after = Change(Starting, index, units);
    var bins = Count(Starting);
    var old = Starting[index];
    var result = after[index];
    return $"Bin {result.slot} [{old.units} to {result.units}], {bins} bins";
}
"""
        rows = plans(stage("Rows.gv", header + helper + initial + caller))
        for left, right in ((helper + initial, caller), (helper, initial + caller)):
            pair = plans(stage("Bins.gv", header + left), stage("Stock.gv", header + right))
            require(pair == rows, "moving Row[] construction changed package or scalar bytes")
        count += verify(rows)
    print("PASS Warehouse", "single control" if before else "split", count, "replies, private scope")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--before", action="store_true", help="reproduce the previous GV2084 split refusal")
    args = parser.parse_args()
    with TemporaryDirectory() as directory:
        check(Path(directory), args.before)
