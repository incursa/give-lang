# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run after building Library and LocalRequests in Release. All edits stay in scratch."""
from hashlib import sha256
import json
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
EXPERIMENTS = HERE.parents[1]
LIB = EXPERIMENTS / "Library/bin/Release/net10.0/Monad.Library.dll"
DRIVER = EXPERIMENTS / "LocalRequests/bin/Release/net10.0/GiveLocalRequests.dll"
FROZEN = EXPERIMENTS.parent / "examples/collections/FrozenDictionary.gv"
ENTRY = "Museum.Counter.Quote"
READ = dict(name="host.Museum.Tickets.PartnerPrice", inputs=["int"], output="int", effect="read")
DENIED = b"Use --table and --allow-read"


def require(ok, detail):
    if not ok:
        raise AssertionError(detail)


def cli(*args, data=b"", reject=None):
    result = subprocess.run(["dotnet", *args], input=data, capture_output=True)
    if reject is None:
        require(result.returncode == 0, (args, result.stderr))
    else:
        require(result.returncode == 1 and not result.stdout and reject in result.stderr,
                (args, reject, result.stdout, result.stderr))
    return result.stdout


def digest(path):
    return sha256(path.read_bytes()).hexdigest()


def pack(path, namespace, source, *dependencies):
    path.write_bytes(cli(LIB, "pack", *dependencies, namespace, source))
    return "--module", path, digest(path)


def variants():
    example = (HERE / "Tickets.gv").read_text()
    lookup = "FrozenGetOr(Prices, exhibit, -1)"
    line = "    var price = FrozenGetOr(Prices, exhibit, PartnerPrice(exhibit));"
    require(example.count(line) == 1, "Update the comparison forms with the example.")
    original = example.replace(line,
        "    var cents = " + lookup + ";\n"
        "    if (cents >= 0) { return cents; }\n"
        "    var price = PartnerPrice(exhibit);")
    yield "guarded", original, None
    explicit = original
    for name in ("Freeze", "AddFrozen", "FrozenGetOr"):
        explicit = explicit.replace(name + "(", name + "<int, int>(")
    yield "explicit", explicit, None
    yield "inline", example.replace("FrozenGetOr(", "FrozenGetOr<int, int>("), None
    yield "inline-inferred", example, None
    local = example.replace(line,
        "    int fallback = PartnerPrice(exhibit);\n"
        "    var price = FrozenGetOr(Prices, exhibit, fallback);")
    yield "typed", local, None
    yield "var", local.replace("int fallback", "var fallback"), None
    # The earlier arrangement kept all storage in an imported pure catalog.
    declaration = original[original.index("private const"):original.index("public int TicketPrice")]
    catalog = ("namespace Museum.Catalog;\nimport FrozenCollections;\n\n" + declaration +
               "public int LocalPrice(int exhibit) {\n    return " + lookup + ";\n}\n")
    split = original.replace(declaration, "").replace("import FrozenCollections;", "import Museum.Catalog;")
    yield "split", split.replace(lookup, "LocalPrice(exhibit)"), catalog
    yield "edited", example.replace("12, 900", "12, 750"), None


def verify(work):
    frozen = pack(work / "frozen.json", "FrozenCollections", FROZEN)
    initial = approval = contract = None
    controls = {}
    for name, source, catalog in variants():
        folder = work / name
        folder.mkdir()
        for file in ("Tickets.gv.json", "Counter.gv", "Counter.gv.json", "Counter.gv.tests.json", "prices.json"):
            shutil.copyfile(HERE / file, folder / file)
        tickets = folder / "Tickets.gv"
        tickets.write_text(source)
        consumer = folder / "Counter.gv"
        table = folder / "prices.json"
        require({r["input"]: r["value"] for r in json.loads(table.read_bytes())["rows"]} ==
                {11: 450, 13: 0, 14: -1}, "the table must omit both local keys")
        if name == "edited":
            tests = folder / "Counter.gv.tests.json"
            tests.write_text(tests.read_text().replace('"900"', '"750"'))

        sources = [FROZEN]
        dependencies = frozen
        if catalog is not None:
            pure = folder / "Catalog.gv"
            pure.write_text(catalog)
            (folder / "Catalog.gv.json").write_text('{"schema":"give.project.v3","source":"Catalog.gv"}\n')
            sources.append(pure)
            dependencies = (*pack(folder / "catalog.json", "Museum.Catalog", pure, *frozen), *frozen)
        reader = pack(folder / "tickets.json", "Museum.Tickets", tickets, *dependencies)
        module = json.loads(reader[1].read_bytes())
        require(module["schema"] == "give.module.v36" and module["reads"] == [READ], module)
        require([e["name"] for e in module["exports"]] == ["TicketPrice"], module["exports"])
        require(module["dependencies"] == [dict(name="Museum.Catalog" if catalog else "FrozenCollections",
                                                 sha256=dependencies[2])], module["dependencies"])
        flags = ("--entry", ENTRY, *reader, *dependencies)
        direct = cli(LIB, "package", "--entry", ENTRY, *sources, tickets, consumer)
        sealed = cli(LIB, "package", *flags, consumer)
        require(direct == sealed, (name, "pinned and source differ"))
        package = folder / "application.json"
        package.write_bytes(sealed)
        proof = json.loads(cli(LIB, "inspect-effects", package, ENTRY))
        require(proof["packageSha256"].lower() == digest(package), proof)
        require(proof["contract"]["operations"] == [dict(READ, resource=None, groups=None, possible=True)], proof)
        site, = proof["evidence"][0]["sites"]
        require(site["body"] == ENTRY and site["possible"], site)

        options = (*flags, "--table", table)
        report = json.loads(cli(DRIVER, "--package", "inspect", *options, consumer))
        identity = report["identity"]
        pins = (*reader, *dependencies)
        require(identity["read"] == READ and identity["packageSha256"] == digest(package) and
                identity["tableSha256"] == digest(table) and
                sorted(m["sha256"] for m in identity["modules"]) == sorted(pins[2::3]), identity)
        grant = report["grantSha256"]
        require(grant == sha256(json.dumps(identity, separators=(",", ":")).encode()).hexdigest(), report)
        test = (DRIVER, "--package", "test", *options)
        if name == "guarded":
            initial, approval, contract = sealed, grant, proof["contract"]
            cli(*test, consumer, reject=DENIED)
            cli(LIB, "package", "--entry", ENTRY, *reader, consumer, reject=b"Missing pinned module")
        else:
            require(proof["contract"] == contract and grant != approval, name)
            if name == "explicit":
                require(sealed == initial, "inference changed the package")
            # A local binding can add slots. Compare exact bytes within each call shape.
            stale = approval
            if name in ("inline", "typed"):
                controls[name] = sealed, proof, grant
            if name in ("inline-inferred", "var"):
                control = "inline" if name == "inline-inferred" else "typed"
                model, effects, stale = controls[control]
                require((sealed, proof) == (model, effects), (name, "inference changed execution"))
                require(grant != stale, (name, "changed source reused approval"))
            if name == "inline-inferred":
                controls["example"] = sealed, grant
            if name == "edited":
                model, stale = controls["example"]
                require(sealed != model and grant != stale, "catalog edit was ignored")
            cli(*test, "--allow-read", stale, consumer, reject=DENIED)

        # Both local keys are absent from the table. An eager fallback would fail.
        result = cli(*test, "--allow-read", grant, consumer)
        require(b"6 cases, checked and prepared" in result, result)
        run = (DRIVER, "--package", "run", *options, "--allow-read", grant, consumer, "-")
        cli(*run, data=b"14\n", reject=b"Give failure: Contract.")
        cli(*run, data=b"15\n", reject=b"No local row for host.Museum.Tickets.PartnerPrice(15)")
        print("PASS", name, "pin", reader[-1], "package", digest(package), "grant", grant)


if __name__ == "__main__":
    with TemporaryDirectory() as root:
        verify(Path(root))
