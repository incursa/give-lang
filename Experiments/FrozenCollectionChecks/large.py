# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build Inventory and a price catalog with the Release CLI. No native target required."""
from hashlib import sha256
import json
from pathlib import Path
from struct import pack
from tempfile import TemporaryDirectory

from cli import ROOT, command, rejected, require, rows

INVENTORY = ROOT / "examples/tables/Inventory.gv"
SOURCE_HASH = "1cd38fea6e93590177cfa561f70d26d1196f23bcee9164a046f14d21e92c0f75"
FRAME_HASH = "35ccd05a63b6b2beda35b6cf01d606c8272b9dcd4475b7952d3e3ecb9917a320"
TABLE_PIN = "22adb122257427fb8499a7e0810fd5a33ef3d7fb3a402f9f947be7509c452ade"
QUERY_PIN = "1bb93b093668b96047845a962473010acac2c3a64fa9a6c2d06601c1446601c5"

CATALOG = (ROOT / "examples/tables/Catalog.gv").read_text()


def type_id(*parts):
    return sha256("\0".join(("give.frozen.type.v1", *parts)).encode()).hexdigest()


def column(kind, port, count, payload, producer=None):
    item = type_id("owned-tree-le.v1", "scalar", port)
    slot = {"kind": kind, "item": {"port": port}}
    value = ""
    if producer:
        record = "record.Price.cents.int.currency.text@unit.Catalog"
        value = type_id("owned-tree-le.v1", "package." + producer, record)
        slot["value"] = {"port": record, "producer": producer}
    schema = type_id("collection-le.v1", kind, item, value)
    slot["typeId"] = schema
    return slot, b"GIVECOL1" + bytes.fromhex(schema) + pack("<i", count) + payload


def encode(columns):
    # No directory offsets, IDs, lengths or data come from the file under test.
    blobs, slots, bindings = {}, [], bytearray()
    for schema, data in columns:
        digest = sha256(data).digest()
        blobs[digest] = data
        binding = bytes.fromhex(schema["typeId"]) + digest + pack("<qq", 0, len(data))
        reference = sha256(b"FrozenResources/reference/1\0" + binding).digest()
        bindings.extend(reference + binding)
        slots.append(dict(schema, id=reference.hex()))
    directory = pack("<8sii", b"GIVETB01", len(blobs), len(slots))
    directory += b"".join(key + pack("<q", len(blobs[key])) for key in sorted(blobs)) + bindings
    return slots, sha256(directory).hexdigest(), directory + b"".join(blobs[key] for key in sorted(blobs))


def build(source, out, columns, entry, *flags):
    printed = command("freeze", *flags, source, out)
    require({f.name for f in out.iterdir()} == {"query.json", "table.gtb", "table.sha256"}, out)
    raw = (out / "query.json").read_bytes()
    pin = sha256(raw).hexdigest()
    require(printed.decode().splitlines() == [pin], "Query approval")
    query = json.loads(raw)
    slots, table, expected = encode(columns)
    require(query["schema"] == "give.collections.v1" and query["slots"] == slots, query["slots"])
    require(query["table"] == table and (out / "table.sha256").read_bytes() == table.encode(), table)
    require((out / "table.gtb").read_bytes() == expected, f"Frame mismatch for {out.name}")
    package = query["package"]
    names = [e["name"] for body in package["bodies"] for e in body["exports"]]
    require(package["exports"] == names == [entry], f"Deployed a producer or validator {names}")
    return pin, query


def refuse(folder, source, reason, *options):
    out = folder / "unpublished"
    for action in (["project-check", *options, source], ["freeze", *options, source, out]):
        error = command(*action, reject=True)
        require(reason.encode() in error, (reason, error))
    require(not out.exists() and not list(folder.glob(".give-frozen-*")), "Partial publication")


def stock(reserve=1, count=1024):
    payload = bytearray()
    for warehouse in range(count):
        shelf = bytes([warehouse % 256, reserve + warehouse // 256])
        payload.extend(pack("<i", 4096) + shelf * 2048)
    return column("Array", "bytes", count, payload)


def inventory(folder):
    original = INVENTORY.read_bytes()
    require(sha256(original).hexdigest() == SOURCE_HASH, "Inventory source changed")
    text = original.decode()
    source = folder / INVENTORY.name
    source.write_bytes(original)
    out = folder / "stock"
    # Each row has 11 loop visits plus one call visit. The two Byte results
    # cost 2 bytes. Concats inspect and produce 2 + 4 + ... + 4096 bytes.
    visits = 1024 * 12
    data = 1024 * (2 + 2 * (8192 - 2))
    payload = 1024 * 4096
    limits = ["--const-iterations", str(visits), "--const-bytes", str(data)]
    command("project-check", *limits, "--const-output", str(payload + 4), INVENTORY)
    pages = stock()
    pin, query = build(source, out, [pages], "Inventory.main", *limits, "--const-output", str(payload + 4))
    require((pin, query["table"], sha256((out / "table.gtb").read_bytes()).hexdigest()) ==
            (QUERY_PIN, TABLE_PIN, FRAME_HASH), "Inventory approval drift")
    # Only the reader runs. Count must not force an invalid page or bin.
    cases = [(["-1", "2147483647"], 1024), (["513", "-1"], 4096),
             (["-2", "-2"], "Bounds"), (["1024", "-1"], "Bounds"),
             (["2147483647", "0"], "Bounds"), (["0", "-2"], "InvalidValue"),
             (["1023", "4096"], "InvalidValue")]
    for warehouse in (0, 255, 256, 513, 1023):
        for index in (0, 1, 4094, 4095):
            value = warehouse % 256 if index % 2 == 0 else 1 + warehouse // 256
            cases.append(([str(warehouse), str(index)], value))
    rows(out, pin, cases, "--iteration-limit", "0")
    for flag, bound in (("--const-output", payload + 4), ("--const-iterations", visits), ("--const-bytes", data)):
        refuse(folder, source, flag, flag, str(bound - 1))
    refuse(folder, source, "--const-slots", "--const-slots", "0")

    # Edit just the private dependency in the same source path.
    source.write_text(text.replace("var reserve = 1", "var reserve = 2"))
    edited = folder / "edited"
    other, changed = build(source, edited, [stock(2)], "Inventory.main")
    require(changed["package"] == query["package"] and changed["table"] != query["table"], "Stale build")
    rejected(edited, pin)
    rejected(out, other)
    rows(edited, other, [(["513", "0"], 1), (["513", "4095"], 4)], "--iteration-limit", "0")

    # Aliases pay for a second count constant, with one set of row charges.
    alias = text.replace("private bytes Shelf",
                         "private const FrozenArray Mirror = FreezeArray(1024, StockPage);\n\nprivate bytes Shelf")
    source.write_text(alias.replace("var page = Pages[warehouse];",
                                    "var page = if (bin == 0) { Mirror[warehouse] } else { Pages[warehouse] };"))
    mirror = folder / "alias"
    shared, _ = build(source, mirror, [pages, pages], "Inventory.main", *limits, "--const-output", str(payload + 8))
    rows(mirror, shared, cases, "--iteration-limit", "0")
    refuse(folder, source, "--const-output", "--const-output", str(payload + 7))

    source.write_text(text.replace("return page;", "return Require(warehouse < 1023, page);"))
    refuse(folder, source, "'Inventory.StockPage' at index 1023 failed (Contract)")
    # The inclusive maximum admits a shape but the zero visit budget
    # stops before entering even the first producer body.
    source.write_text(text.replace("FreezeArray(1024", "FreezeArray(1048576"))
    refuse(folder, source, "--const-iterations", "--const-iterations", "0")
    for count in (-1, 1048577):
        source.write_text(text.replace("FreezeArray(1024", f"FreezeArray({count}"))
        refuse(folder, source, "GV2088", "--const-iterations", "0")
    source.write_text(text.replace("FreezeArray(1024", "FreezeArray(0"))
    empty = folder / "empty"
    zero, _ = build(source, empty, [stock(count=0)], "Inventory.main", "--const-iterations", "0", "--const-output", "4")
    rows(empty, zero, [(["-1", "0"], 0), (["0", "0"], "Bounds")])
    source.write_bytes(original)
    restored, _ = build(source, folder / "restored", [pages], "Inventory.main")
    require(restored == pin, "Clean rebuild drift after failed builds and edits")
    source.unlink()
    rows(out, pin, cases, "--iteration-limit", "0")
    print("PASS Inventory, 1024 x 4096 bytes, exact budgets, alias, edits and dormant reads", pin)


def catalog_columns(folder, text):
    # Recreate the two selected exports separately through the ordinary CLI.
    # Do not copy the nominal digest from the query being checked.
    producer = folder / "Producer.gv"
    declarations = text.split("private int SaleSku")[0]
    producer.write_text(declarations.replace("private record", "public record")
                        .replace("private int Sku", "public int Sku")
                        .replace("private Price Offer", "public Price Offer"))
    package = command("package", "--entry", "Catalog.Sku", "--record-entry", "Catalog.Offer", producer)
    producer.unlink()
    keys = [pack("<i", k) for k in (514, 343, 172, 1)]
    offers = [pack("<ii", cents, 3) + b"USD" for cents in (799, 774, 749, 724)]
    sale = b"".join(sorted(keys[::2]))
    prices = b"".join(k + v for k, v in sorted(zip(keys, offers)))
    return [column("Set", "int", 2, sale), column("Map", "int", 4, prices, sha256(package).hexdigest())]


def catalog(folder):
    source = folder / "Catalog.gv"
    source.write_text(CATALOG)
    # Two int counts, two set members and four (int, int, USD) pairs.
    limits = ["--const-output", "60", "--const-iterations", "6"]
    out = folder / "catalog"
    pin, initial = build(source, out, catalog_columns(folder, CATALOG), "Catalog.main", *limits)
    cases = [([str(k)], result) for k, result in [
        (-1, 4), (-2, 2), (0, -1), (514, 749), (343, 774), (-3, "Bounds"), (172, 699), (1, 724)]]
    rows(out, pin, cases, "--iteration-limit", "0")
    refuse(folder, source, "--const-output", "--const-output", "59")
    refuse(folder, source, "--const-iterations", "--const-iterations", "5")

    # All values still pass, but changing the private predicate changes the
    # producer identity. The unrelated set and the deployed reader stay fixed.
    tighter = CATALOG.replace("cents >= 0", "cents >= 724")
    source.write_text(tighter)
    revised = folder / "revised"
    new_pin, updated = build(source, revised, catalog_columns(folder, tighter), "Catalog.main", *limits)
    require(initial["package"] == updated["package"] and initial["slots"][0] == updated["slots"][0] and
            initial["slots"][1]["typeId"] != updated["slots"][1]["typeId"], "Validator identity")
    rejected(revised, pin)
    rejected(out, new_pin)
    rows(revised, new_pin, cases)
    source.write_text(CATALOG.replace("cents >= 0", "cents >= 725"))
    refuse(folder, source, "'Catalog.Offer' at index 3 failed (Contract)")
    source.write_text(CATALOG.replace("514 - i * 171", "514"))
    refuse(folder, source, "Duplicate frozen key")
    source.unlink()
    rows(out, pin, cases)
    print("PASS catalog, nominal map, sale set, independent producer package and validator edits", pin)


if __name__ == "__main__":
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(dir=ROOT / "tmp", prefix="frozen-large-") as tmp:
        inventory(Path(tmp))
        catalog(Path(tmp))
