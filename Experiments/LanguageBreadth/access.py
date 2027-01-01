# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise the same checkout from source, a sealed dependency and two model encodings."""
import hashlib
import json
from pathlib import Path
from tempfile import TemporaryDirectory
from periods import GIVE, LIB, ROOT, replay, require, run

SAMPLE = ROOT / "examples/access"


def check(folder):
    tags, rates, local, client = [SAMPLE / (name + ".gv") for name in ("Tags", "Rates", "Checkout", "Client")]
    tag_project, rate_project, consumer = [SAMPLE / (name + ".build.gv.json") for name in ("Tags", "Rates", "Client")]
    module = folder / "prices.json"
    module.write_bytes(run(GIVE, "pack", "Prices", tag_project, rate_project))
    pin = hashlib.sha256(module.read_bytes()).hexdigest()
    require(run("dotnet", LIB, "pack", "Prices", rate_project, tag_project) == module.read_bytes(), "module order")
    api = json.loads(module.read_bytes())
    require([e["name"] for e in api["exports"]] == ["Quote"] and [t["name"] for t in api["types"]] == ["Tag"], api)
    require([m["name"] for m in api["types"][0]["members"]] == ["Sale", "Original"], api)
    linked = folder / "quote.json"
    linked.write_bytes(run(GIVE, "link", module, pin, consumer))
    require(json.loads(run(GIVE, "run-plan", linked, "-", data=b"100")) == "95", "linked total")
    source, package = folder / "local.json", folder / "client.json"
    source.write_bytes(run(GIVE, "package", "--entry", "Shop.main", tags, rates, local))
    package.write_bytes(run(GIVE, "package", "--module", module, pin, client))
    for candidate in source, package:
        doc = json.loads(candidate.read_bytes())
        require(doc["exports"] == ["Shop.main"], "additional route")
        names = {e["name"] for body in doc["bodies"] for e in body["exports"]}
        require({"Prices.Nonnegative", "Prices.Tag.Tenths", "Prices.Tag.Saving", "Prices.Tax"} <= names, names)
        require(("Prices.Quote" in names) == (candidate == package), "unselected root")
    listing, encoded, restored = (folder / name for name in ("app.gasm", "app.gmb", "restored.json"))
    for start, end in [(package, listing), (listing, encoded), (encoded, restored)]:
        run(GIVE, "model", "owned", start, end)
    require(package.read_bytes() == restored.read_bytes(), "entry identity")
    prices = [-2**31, -1, *range(203), 2**31 - 1]
    frames = [dict(id=str(n), entry="Shop.main", args=[str(n)]) for n in prices]
    expected = {str(n): (None, "Contract") if n < 0 else (str(n - n//10 + n//20), None) for n in prices}
    for hidden in ["Prices.Quote", "Prices.Tax", "Prices.Nonnegative", "Prices.Tag.Saving", "Prices.Tag.Tenths"]:
        frames.append(dict(id=hidden, entry=hidden, args=["100"]))
        expected[hidden] = (None, "InvalidRequest")
        run("dotnet", LIB, "package", "--entry", hidden, "--module", module, pin, client, failure=b"inaccessible")
    for artifact in (source, package, restored):
        for strict in (False, True):
            replay(artifact, frames, expected, strict)

    # Neither an unselected helper nor a matching namespace grants access.
    run("dotnet", LIB, "package", "--module", module, pin, local, failure=b"GV2011")
    run("dotnet", LIB, "package", "--module", module, pin, rates, client, failure=b"sealed namespace")
    bad = folder / "Bad.gv"
    bad.write_text(client.read_text() + "\nint Unused(int n){return Tag(n).Tenths();}\n")
    run("dotnet", LIB, "package", "--entry", "Shop.main", tags, rates, bad, failure=b"GV2011")
    bad.write_text(tags.read_text().replace("internal operation", "public operation"))
    run("dotnet", LIB, "package", bad, rates, local, failure=b"GV4011")
    bad.write_text(tags.read_text().replace("int cents;", "private int cents;"))
    run("dotnet", LIB, "package", bad, rates, local, failure=b"GV4013")
    (folder / "Bad.gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=bad.name)))
    bad.write_text(client.read_text().replace("Quote(cents)", "Tag(cents).Saving().cents"))
    run("dotnet", LIB, "link", module, pin, bad, failure=b"GV4014")
    bad.write_text(tags.read_text().replace("self.cents / 10", "self.cents / 20"))
    module.write_bytes(run("dotnet", LIB, "pack", "Prices", bad, rate_project))
    run("dotnet", LIB, "package", "--module", module, pin, client, failure=b"pin")
    run("dotnet", LIB, "link", module, pin, consumer, failure=b"pin")
    print(f"PASS package access, {len(frames)} requests per artifact and mode, model, sealed API and stale pin")


if __name__ == "__main__":
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(dir=ROOT / "tmp", prefix="Visibility ") as work:
        check(Path(work))
