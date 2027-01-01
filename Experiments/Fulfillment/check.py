# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build Library, RequestHost and RecordRunner in Release. Run python3 -B check.py
with optional --out NEW_DIRECTORY to keep the artifacts for give serve and give run-plan.
For example, after creating a new directory named tmp/orders with --out tmp/orders,

  echo '{"id":"one","entry":"Fulfillment.Api.Quote","args":["3","5","9"]}' | ./give serve tmp/orders/pure.json
  echo '{"type":"QuoteInput","fields":{"units":"3","stock":"5","price":"9"}}' | ./give run-plan tmp/orders/numeric.json -

service.json exposes Submit and Quote and needs actual provider bindings.
pure.json exposes Validate and Quote. portable.json accepts Request(frame, stock, price).
numeric.json accepts QuoteInput(units, stock, price) for checked CIL and Wasm lowering.
The operation id is a positive signed 64-bit integer. SKU and units are positive
unsigned 16-bit integers. Each request is one fixed-width 12-byte big-endian frame.
Publication is ordered once per accepted invocation. The provider owns retry
deduplication and must return a positive receipt, including for a zero charge.
"""
import argparse
import base64
from hashlib import sha256
import json
from pathlib import Path
import struct
import subprocess
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
LIB = HERE.parent / "Library/bin/Release/net10.0/Monad.Library.dll"
HOST = HERE.parent / "RequestHost/bin/Release/net10.0/RequestHost.dll"
RUNNER = HERE.parent / "RecordRunner/bin/Release/net10.0/RecordRunner.dll"
BINARY = "23f34ba9ebad76226f4bbcead7c4a7b0cd73a4d1172e83dc7cbfa18c45425dea"
ORDERS = "5a71b0dde17fd70f6dcd70904cb2705a1e61da0e2a332e987d232f6007ed0591"
SUBMIT, QUOTE, VALIDATE = ("Fulfillment.Api." + name for name in ("Submit", "Quote", "Validate"))
MAIN = "Fulfillment.Portable.main"
NUMERIC = "Fulfillment.Numeric.main"
MAX = 2**31 - 1


def require(ok, detail):
    if not ok:
        raise AssertionError(detail)


def run(*args, data=b"", reject=None):
    result = subprocess.run(["dotnet", *args], input=data, capture_output=True, cwd=ROOT)
    if reject:
        require(result.returncode == 1 and not result.stdout and reject in result.stderr, (args, result.stderr))
    else:
        require(result.returncode == 0, (args, result.stderr))
    return result.stdout


def requests(path, cases, *options):
    frames = []
    expected = {}
    for i, (entry, args, value, failure) in enumerate(cases):
        frames.append(json.dumps(dict(id=str(i), entry=entry, args=args)))
        expected[str(i)] = dict(id=str(i), value=value, failure=failure, calls=[], publication=None)
    data = ("\n".join(frames) + "\n").encode()
    for mode in (["--checked"], ["--workers", "2"]):
        replies = run(HOST, "--serve", path, *options, *mode, data=data)
        pending = expected.copy()
        for line in replies.splitlines():
            actual = json.loads(line)
            wanted = pending.pop(actual["id"])
            require(actual == wanted, (mode, wanted, actual))
        require(not pending, pending)
    return 2 * len(frames)


def encode(frame):
    return base64.b64encode(frame).decode("ascii")


def request(frame, stock, price):
    return dict(type="Request", fields=dict(frame=encode(frame), stock=str(stock), price=str(price)))


def variants(folder, library, api, deps):
    """Same provider ports. Only the callee demand and local order vary."""
    source = library.read_text()
    consumer = api.read_text()
    stock, price = "    var stock = Available(order.sku);", "    var price = UnitPrice(order.sku);"
    require(consumer.count(stock + "\n" + price) == 1 and
            source.count("Minimum(stock, price) >= 0") == 1, "Demand controls need review")
    controls = folder / "variants"
    controls.mkdir()

    def stage(name, text):
        file = controls / (name + ".gv")
        file.write_text(text)
        file.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=file.name)))
        return file

    for policy, condition in (("stock", "Minimum(stock, price) >= 0"), ("price", "Minimum(price, stock) >= 0"),
                              ("guard", "stock >= 0 && price >= 0")):
        body = stage(policy, source.replace("Minimum(stock, price) >= 0", condition))
        data = run(LIB, "pack", *deps, "Fulfillment.Orders", body)
        module = controls / (policy + ".module")
        module.write_bytes(data)
        pin = sha256(data).hexdigest()
        for serial in (False, True):
            for swap in (False, True):
                mode = ("serial" if serial else "ordinary") + ("-pa" if swap else "-ap")
                program = consumer.replace(stock + "\n" + price, price + "\n" + stock) if swap else consumer
                if serial:
                    program = program.replace("public long Submit", "public serial long Submit")
                entry = stage(mode, program)
                service = run(LIB, "package", *deps, "--module", module, pin, "--entry", SUBMIT, entry)
                original = run(LIB, "package", "--entry", SUBMIT, folder / "Endian.gv", body, entry)
                require(service == original, f"{policy} {mode} changed at a pin")
                (controls / f"{policy}-{mode}.json").write_bytes(service)


def check(folder):
    def save(name, data):
        path = folder / name
        path.write_bytes(data)
        return path

    def stage(source):
        save(source.name + ".json", json.dumps(dict(schema="give.project.v3", source=source.name)).encode())
        return save(source.name, source.read_bytes())

    endian = stage(HERE.parent / "TypesBcl/Binary/Endian.gv")
    files = ("Orders.gv", "Api.gv", "Portable.gv", "Numeric.gv")
    orders, api, portable, numeric = [stage(HERE / name) for name in files]
    binary = save("binary.json", run(LIB, "pack", "Give.Binary", endian))
    require(sha256(binary.read_bytes()).hexdigest() == BINARY, "Give.Binary pin changed")
    deps = ["--module", binary, BINARY]

    def pack(source):
        return run(LIB, "pack", *deps, "Fulfillment.Orders", source)

    module = save("orders.json", pack(orders))
    require(sha256(module.read_bytes()).hexdigest() == ORDERS, "Fulfillment.Orders pin changed")
    pins = [*deps, "--module", module, ORDERS]
    routes = ["--entry", SUBMIT, "--entry", QUOTE]
    pure_routes = ["--entry", VALIDATE, "--entry", QUOTE]
    full = run(LIB, "package", *pins, *routes, api)
    require(full == run(LIB, "package", *routes, endian, orders, api), "pinned service changed")
    service = save("service.json", full)
    gateway = stage(HERE / "Gateway.gv")
    application = ["--record-entry", "Fulfillment.Gateway.InspectOrder", "--entry", SUBMIT]
    combined = run(LIB, "package", *pins, *application, api, gateway)
    require(combined == run(LIB, "package", *application, endian, orders, api, gateway),
            "application identity changed after library relocation")
    save("application.json", combined)
    run(HOST, "--serve", service, reject=b"Missing or incompatible 'host.Fulfillment.Api.")
    pure = save("pure.json", run(LIB, "package", *pins, *pure_routes, api))
    scalar = save("portable.json", run(LIB, "link", *deps, module, ORDERS, portable))
    require(json.loads(scalar.read_bytes())["schema"].startswith("give.scalar."), "expected a scalar")

    target = save("numeric.json", run(LIB, "link", *deps, module, ORDERS, numeric))
    lowering = json.loads(run(LIB, "explain-plan", target))
    require(set(lowering["targets"]) == {"cil", "wasm"} and lowering["api"]["leaves"] == ["int"] * 3
            and lowering["api"]["output"] == "int", "expected three integer inputs and an integer result")

    # No edge between the reads at Submit is necessary but insufficient. A lazy
    # callee can guard its second parameter with the first. Inspect both levels.
    bodies = json.loads(full)["bodies"]

    def body(name):
        plan, = [x["plan"] for unit in bodies for x in unit["exports"] if x["name"] == name]
        return [step["activity"] for step in plan["steps"]]

    minimum = body("Fulfillment.Orders.Minimum")
    a, b, compare = minimum[:3]
    require(a["name"] == b["name"] == "Parameter" and compare["name"] == "Less"
            and compare["inputs"] == [a["id"], b["id"]]
            and all(not step["guards"] and not step["after"] for step in (a, b, compare)), minimum)
    charge = body("Fulfillment.Orders.Charge")
    join, = [x for x in charge if x["name"] == "call.Fulfillment.Orders.Minimum"]
    require(join["inputs"] == [charge[1]["id"], charge[2]["id"]] and not join["after"], join)
    guard, = join["guards"]
    flag, = [x for x in charge if x["id"] == guard]
    test, = [x for x in charge if x["id"] in flag["inputs"]]
    require(flag["name"] == "Flag" and test["name"] == "Greater" and
            test["inputs"][0] == charge[0]["id"], test)
    submit = body(SUBMIT)
    calls = [x for x in submit if x["effect"] != "pure"]
    by_name = {call["name"]: call for call in calls}
    require(len(calls) == len(by_name) == 3, calls)
    for name in ("Available", "UnitPrice"):
        read = by_name["host.Fulfillment.Api." + name]
        require(read["effect"] == "read" and not read["after"] and not read["guards"], read)
    calculate, = [x for x in submit if x["name"] == "call.Fulfillment.Orders.Charge"]
    require(calculate["inputs"][1:] == [by_name["host.Fulfillment.Api." + n]["id"]
                                      for n in ("Available", "UnitPrice")], calculate)
    publish = by_name["host.Fulfillment.Api.Publish"]
    require(publish["effect"] == "ordered" and publish["resource"] == "fulfillment" and publish["guards"], publish)

    frame = struct.Struct(">qHH").pack
    sample = frame(42, 513, 3)
    malformed = [sample[:n] for n in range(12)] + [
        sample + b"\x00", sample * 2, frame(-1, 1, 1), frame(0, 1, 1), frame(1, 0, 1), frame(1, 1, 0)]
    cases = [(VALIDATE, [encode(data)], None, "Contract") for data in malformed]
    records = [(MAIN, [request(data, 8, 9)], None, "Contract") for data in malformed]
    for ident, sku, units in [(1, 1, 1), (42, 513, 3), (2**63 - 1, 65535, 65535)]:
        cases.append((VALIDATE, [encode(frame(ident, sku, units))], str(ident), None))

    quotes = []
    for units, stock, price, value, failure in [
        (3, 3, 9, "27", None), (2, 8, 0, "0", None), (1, 1, MAX, str(MAX), None),
        (65535, 65535, 1, "65535", None), (2, 1, MAX, "-1", None), (2, 2, MAX, None, "Overflow"),
        (0, 8, 9, None, "Contract"), (1, -1, 9, None, "Contract"), (2, 1, -1, None, "Contract")]:
        args = dict(units=str(units), stock=str(stock), price=str(price))
        cases.append((QUOTE, list(args.values()), value, failure))
        quotes.append((NUMERIC, [dict(type="QuoteInput", fields=args)], value, failure))
        records.append((MAIN, [request(frame(42, 513, units), stock, price)], value, failure))
    count = requests(pure, cases) + requests(scalar, records, "--scalar", MAIN)
    count += requests(target, quotes, "--scalar", NUMERIC)
    payload = json.dumps(request(sample, 5, 9)).encode()
    require(json.loads(run(RUNNER, scalar, "-", data=payload)) == "27", "standalone quote")

    fields = dict(units="3", stock="5", price="9")
    sample_quote = json.dumps(dict(type="QuoteInput", fields=fields)).encode()
    require(json.loads(run(RUNNER, target, "-", data=sample_quote)) == "27", "numeric quote")

    # A private promotional rule changes a fresh build but never the already pinned one.
    with TemporaryDirectory() as temp:
        edited = Path(temp) / orders.name
        edited.with_suffix(".gv.json").write_bytes(orders.with_suffix(".gv.json").read_bytes())
        edited.write_text(orders.read_text().replace("return units * price;",
                          "if (price == 0) { return 0; } return units * price - 1;"))
        changed = Path(temp) / "edited.json"
        changed.write_bytes(pack(edited))
        pin = sha256(changed.read_bytes()).hexdigest()
        require(pin != ORDERS, "private edit retained old pin")
        run(LIB, "link", *deps, changed, ORDERS, portable, reject=b"incorrect SHA-256 pin")
        promo = Path(temp) / "promo.json"
        promo.write_bytes(run(LIB, "link", *deps, changed, pin, portable))
        require(json.loads(run(RUNNER, promo, "-", data=payload)) == "26", "new pricing rule")
        require(scalar.read_bytes() == run(LIB, "link", *deps, module, ORDERS, portable), "old pin changed")
    variants(folder, orders, api, deps)
    print("PASS fulfillment", count, "pure replies, service", sha256(full).hexdigest())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path)
    args = parser.parse_args()
    if args.out:
        folder = args.out.resolve()
        folder.mkdir()
        check(folder)
    else:
        with TemporaryDirectory() as directory:
            check(Path(directory))
