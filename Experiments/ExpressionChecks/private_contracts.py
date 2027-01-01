# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build the postage library with and without a pin, then replay the executable models."""
from hashlib import sha256
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from indexing import LIBRARY, ROOT, TOOL, check, run, source
from primitives import call


def price_cases():
    for grams in (-2**31, -1, 0, 1, 99, 100, 101, 199, 200, 201, 350, 9999, 2**31-1):
        cents = str(75 + 20 * ((grams + 99) // 100)) if grams > 0 else None
        yield "Shop.main", [str(grams)], cents, None if cents else "Contract"


def exercise(folder):
    cases = list(price_cases())
    root = ROOT / "examples/refinements/Postage"
    rates, shop = root / "Rates.gv", root / "Upgrade.gv"
    pin = folder / "Postage.json"
    payload = run("dotnet", LIBRARY, "pack", "Postage", rates)
    module = json.loads(payload)
    check(module["schema"] == "give.module.v21" and not module["types"] and
          [e["name"] for e in module["exports"]] == ["Quote"], "private contract on module surface")
    pin.write_bytes(payload)
    digest = sha256(payload).hexdigest()

    # The operation declaration counts once. An override refers to a normal
    # function, already counted as one of the five library functions.
    args = ("dotnet", LIBRARY, "package", "--entry", "Shop.main")
    run(*args, "--declarations", "11", rates, shop, reject="Binding 12 declarations")
    expected = run(*args, "--declarations", "12", rates, shop)
    actual = run(*args, "--module", pin, digest, shop)
    check(actual == expected and json.loads(actual)["schema"] == "give.entries.v3",
          "source and imported bodies differ")
    package = folder / "quote.json"
    package.write_bytes(actual)
    call(package, cases)
    plan = folder / "upgrade.json"
    plan.write_bytes(run("dotnet", LIBRARY, "link", pin, digest, shop))
    call(plan, cases, scalar=True)

    # The existing owned profile can replay the selector and its guarded
    # dispatch. A client cannot declare an input of the private type.
    listing, compact, restored = (folder / ("quote." + ext) for ext in ("gasm", "gmb", "again.json"))
    for a, b in ((package, listing), (listing, compact), (compact, restored)):
        run("dotnet", TOOL, "owned", a, b)
    check(restored.read_bytes() == actual, "private operation round trip")
    call(restored, cases)

    forged = source(folder, "Private", "namespace Shop;import Postage;public int main(int n){return Express(n).cents;}")
    run(*args, "--module", pin, digest, forged, reject="MS5106")
    # An old schema must fail even with the digest of the changed bytes.
    downgraded = payload.replace(b"give.module.v21", b"give.module.v20", 1)
    pin.write_bytes(downgraded)
    run("dotnet", LIBRARY, "link", pin, sha256(downgraded).hexdigest(), shop, reject="GV2121")
    print(f"PASS Postage module and retained source, {len(cases)} inputs per scheduler and route, "
          "declaration budget, visibility and old profile refusal")


if __name__ == "__main__":
    with TemporaryDirectory() as scratch:
        exercise(Path(scratch))
