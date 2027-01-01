# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Replay the checked numeric deployment boundary across Give v3 projects.

Run in a clean copy. The ordinary deployment tests use independent expected
answers. This inventory compares additional inputs with checked execution.
"""
import argparse
from collections import Counter
from contextlib import redirect_stdout
from hashlib import sha256
import json
from pathlib import Path
import random
import subprocess
import sys
from tempfile import TemporaryDirectory
from typing import NamedTuple

from check import LIB, ROOT, deploy, require, run

HOST = ROOT / "Experiments/NumericHost/bin/Release/net10.0/GiveApp.dll"


def projects(directory, names):
    return [f"{directory}/{name}.gv.json" for name in names.split()]


# These are build inputs. A manifest can name a source other than its
# own stem, and a caller's directory alone does not identify its library.
LIBRARIES = {
    "Prices": (projects("examples/access", "Tags.build Rates.build"),
               projects("examples/access", "Client.build")),
    "Incursa.Time": (projects("examples/periods", "Instants Periods"),
                     projects("examples/periods", "Intersection Length Move Window")),
    "Print.Press": (projects("examples/print", "Press"), projects("examples/print", "Dispatch")),
    "Uuid": (projects("examples/give", "Uuid"), projects("examples/give", "Normalize")),
    "Decimal": (projects("examples/give", "Decimal"),
                projects("Experiments/DecimalPipeline", "Add Fee Format Parse") +
                projects("Experiments/RecordInputChecks", "Add Fee Format Parse") +
                projects("Experiments/IncursaTypes", "Charge Money") +
                projects("examples/decimal", "Normalize Quotient Triple") +
                projects("examples/give", "RoundCents")),
    "Calendar": (projects("Experiments/TypesBcl", "Calendar"),
                 projects("Experiments/TypesBcl", "FixedDuration MonthOnly NormalizeMonth ParseFixed") +
                 projects("examples/periods", "CheckElapsed") + projects("examples/reminders", "ReadDelay")),
}


# Standalone is an explicit route. New imports must never fall through
# to project-plan just because the module is not in LIBRARIES.
STANDALONE = [
    *projects("Benchmarks/Matched/Give", "alpha capacity civil orient route"),
    *projects("Benchmarks/MatchedNext", "Alerts Http Settlement"),
    *projects("Experiments/ConsoleChecks", "Details Measure Prompt Style Welcome"),
    *projects("Experiments/Editor/examples", "Numbers Squares"),
    *projects("Experiments/ExpressionChecks", "Batch BracketWindow ByteWindow Rates Scan"),
    *projects("Experiments/FareConsumer", "Fares"),
    *projects("Experiments/IncursaTypes", "LegacyPairs Period"),
    *projects("Experiments/NumericHost/examples", "CapacityStatus Dispatch Duty Fares Packing Quote Rental Restock Toggle"),
    *projects("Experiments/PayloadWriter", "Telemetry"),
    *projects("Experiments/PlatformStudy", "Fenced Idempotency Lease"),
    *projects("Experiments/SensorConsumer", "Sensor"),
    *projects("Experiments/TypesBcl/Binary", "Pages"),
    *projects("Experiments/SensorWriter", "Encode"),
    *projects("Experiments/StringConstants/examples", "Boxes Letters"),
    *projects("Experiments/StringConstants/examples/short", "Boxes"),
    *projects("examples/decimal", "Addition Providers"),
    *projects("examples/generics", "Postage Slots"),
    *projects("examples/give", "Amounts Charges Hundred ParseAmount Portion Window"),
    *projects("examples/invoice", "Invoice"),
    *projects("examples/learn", "Adjustments Boxes Cards Classes Fares First Freight GuestList Hello LastScalar "
              "Orders Packing Penny Readings Receipt Reversal Savings Signals TextSize Tickets Unwrap Welcome Words"),
    *projects("examples/learn/Shop", "Booklet"),
    *projects("examples/print", "Booklet"),
    *projects("examples/receivers", "Checked First"),
    *projects("examples/records", "Total"),
    *projects("examples/refinements", "Readable"),
    *projects("examples/segments", "Packets Telemetry"),
    *projects("examples/text", "FieldLog HexDigit HexInput Letters Roster"),
    *projects("examples/unified", "Bill Bytes Frames Label Projection Readings"),
]

SCOPED = [
    *projects("Experiments/ArrayExamples", "Series"),
    *projects("Experiments/DictionaryExamples", "Direct"),
    *projects("Experiments/ArrayChecks/alternatives", "Lexemes Reader Analyze"),
    *projects("Experiments/ArrayChecks/parcels", "Loads Price Travel"),
    *projects("examples/collections/assembly", "Parts Assembly Estimate"),
    *projects("Experiments/IncursaCompatibility/CalendarShift", "Gregorian Units"),
    *projects("Experiments/IncursaCompatibility/CalendarShift/Probes", "Float Nullable"),
    *projects("Experiments/IncursaCompatibility/Pinned", "Client Cycles Statements"),
    *projects("Experiments/LibraryDesk", "Batch Desk Shelf"),
    *projects("Experiments/LibraryDesk/Museum", "Counter Tickets"),
    *projects("Experiments/ShippingQuote", "Counter Projections Weight"),
    *projects("Experiments/ShippingQuote/Nested", "Carrier Desk"),
    *projects("Experiments/ShippingQuote/edited", "Weight"),
    *projects("Experiments/TypesBcl/Binary", "TextFields LabelPage Wrapping Pulse"),
    *projects("Experiments/TypesBcl/Http", "Headers Protocol Request"),
    *projects("Experiments/TypesBcl/Radix", "Radix Hex"),
    *projects("Experiments/TypesBcl/Json", "JsonStrings LabelLine"),
    *projects("Experiments/TypesBcl/ScalarText", "Cursor Fields Ordinal Substring"),
    *projects("Experiments/TypesBcl/ScalarText/checks", "Find FirstField Key SearchText"),
    *projects("Experiments/TypesBcl/ScalarText/import-repro", "Import"),
    *projects("examples/collections", "Buckets Dictionary FrozenDictionary IndexedDictionary Ordinals Page Progressions Sequences Stack"),
    *projects("examples/collections/buckets", "Sorter Dispatch"),
    *projects("examples/collections/inventory/movements", "Inventory Restock"),
    *projects("examples/collections/words", "Words Tally Occurrences"),
    *projects("examples/collections/ids", "Weights"),
    *projects("examples/collections/receiving", "Receiving Gate Dispatch"),
    *projects("examples/collections/growth", "ParcelDesk"),
    *projects("examples/collections/batches", "Station Review Office"),
    *projects("examples/collections/trivia", "Tokens Highlights Layout"),
    *projects("examples/collections/orders", "Orders Counter Sales Equipment Receipts Register"),
    *projects("examples/collections/gauges", "Gauges"),
    *projects("Experiments/TypesBcl/ScalarText", "Positions"),
    *projects("Experiments/SelfHosting", "Lexer Assemble Parser Frontend"),
    *projects("examples/collections/inventory", "Length Stock"),
    *projects("examples/collections/inventory/bins", "Desk Locations Stock"),
    *projects("examples/collections/inventory/bins/frozen", "Stock"),
    *projects("examples/collections/inventory/bins/supply", "Desk"),
    *projects("examples/collections/inventory/bins/supply/order", "Order"),
    *projects("examples/collections/inventory/bins/typed", "Counter Locations Stock"),
    *projects("examples/collections/inventory/bins/typed/frozen", "Locations Stock"),
    *projects("examples/collections/inventory/grow", "Stock"),
    *projects("examples/collections/inventory/reuse", "Counter Desk Stock"),
    *projects("examples/collections/predicates", "BuildChecks Colocated ImportedOrdinals Predicates RateChecks RateLaws"),
    *projects("examples/collections/readings", "Display History Station"),
    *projects("examples/collections/sets", "Set Picking"),
    *projects("examples/fastid/array", "Alphabet"),
    *projects("examples/fastid/dictionary", "Alphabet Encoding"),
    *projects("examples/fastid/frozen", "Alphabet"),
    *projects("examples/learn/ConsoleLibrary", "Ask Report Show Steps"),
    *projects("examples/learn/LabelStudio", "PrintCost SheetCount Sheets"),
    *projects("examples/learn/LabelStudio/Serial", "SheetCount"),
    *projects("examples/learn/Temperature", "Difference Reading ThermalUnits"),
    *projects("examples/learn/TileShop", "Packing Till Warehouse"),
    *projects("examples/refinements/Postage", "Rates Upgrade"),
]

# The three Handling pins grow by one manifest at a time. Earlier callers
# keep their original dependencies even as the library grows.
LOOP_MODULES = [
    ("Transit", projects("examples/fares", "Tariff"),
     projects("examples/fares", "Trip Day Shifts NamedShifts ConditionalFares ConditionalShifts LimitedFares "
              "LimitedShifts BudgetFares BudgetShifts SharedFares SharedShifts FilteredFares FilteredShifts "
              "RuntimeFares RuntimeShifts")),
    ("Handling", projects("examples/warehouse", "Handling"),
     projects("examples/warehouse", "Queues Constrained NamedLimits")),
    ("Handling", projects("examples/warehouse", "Limits"),
     projects("examples/warehouse", "HelperLimits WithDelays Report Adjusted Workshop Spare Minimum")),
    ("Handling", projects("examples/warehouse", "RepairPolicy"), projects("examples/warehouse", "Allowance")),
]


def module_groups():
    for name, (parts, callers) in LIBRARIES.items():
        yield name, parts, callers
    yield from LOOP_MODULES


EXPORTS = {
    "examples/periods/Move.gv.json": ("record", 1),
    "Experiments/FareConsumer/Fares.gv.json": ("record", 1),
    "Experiments/SensorConsumer/Sensor.gv.json": ("record", 2),
    "Experiments/SensorWriter/Encode.gv.json": ("writer", 1),
    "Experiments/PayloadWriter/Telemetry.gv.json": ("writer", 2),
}

SOURCE_ALIASES = {key: key.replace(".build.gv.json", ".gv")
                  for key in projects("examples/access", "Tags.build Rates.build Client.build")}

LEGACY = {
    "Benchmarks/Discovery/Frames.gv.json": "segments",
    "Benchmarks/Jq/Case.gv.json": "records",
    "Benchmarks/LogScan/LogScan.gv.json": "records",
}


def check_routes(manifests, legacy):
    keys = STANDALONE + SCOPED
    programs = set(STANDALONE)
    for _, parts, clients in module_groups():
        keys.extend(parts + clients)
        programs.update(clients)
    require(EXPORTS.keys() <= programs, "Missing CIL export input")
    duplicates = sorted(k for k, count in Counter(keys).items() if count > 1)
    require(not duplicates, f"Conflicting project routes: {duplicates}")
    expected = set(keys)
    require(expected == manifests.keys(),
            f"Unrouted projects: {sorted(manifests.keys() - expected)}. Missing: {sorted(expected - manifests.keys())}")
    require(legacy == LEGACY, f"Check legacy profile routes: {legacy}")
    for key, source in manifests.items():
        # The three Prices projects intentionally use *.build.gv.json.
        expected_source = SOURCE_ALIASES.get(key, key.removesuffix(".json"))
        require(source == expected_source, f"Check project {key}: expected {expected_source}, got {source}")


def source_projects():
    manifests, legacy = {}, {}
    for directory in ("examples", "Experiments", "Benchmarks"):
        for path in (ROOT / directory).rglob("*.gv.json"):
            name = path.relative_to(ROOT)
            if any(part in {"bin", "obj", "node_modules", "tmp"} for part in name.parts):
                continue
            doc = json.loads(path.read_bytes())
            source = name.with_name(doc["source"])
            require(source.suffix == ".gv" and (ROOT / source).is_file(), f"Missing Give source for {name}")
            if doc["schema"] in ("give.project.v1", "give.project.v2"):
                legacy[name.as_posix()] = doc["profile"]
                continue
            require(doc["schema"] == "give.project.v3" and set(doc) == {"schema", "source"}, name)
            manifests[name.as_posix()] = source.as_posix()
    check_routes(manifests, legacy)
    return manifests, legacy


def compile_project(*args):
    return run("dotnet", LIB, *args)


def build_modules(work, manifests):
    modules, clients = {}, {}
    files = {}
    for name, parts, callers in module_groups():
        for key in parts + callers:
            require(key in manifests and key not in modules and key not in clients, f"Check {name} dependency {key}")
        inputs = files.setdefault(name, [])
        inputs.extend(parts)
        data = compile_project("pack", name, *inputs)
        pin = sha256(data).hexdigest()
        module = work / (pin + ".json")
        module.write_bytes(data)
        for key in parts:
            modules[key] = dict(kind="library", module=name, moduleSha256=pin, parts=inputs.copy())
        for key in callers:
            clients[key] = (name, module, pin)
    return modules, clients


def reject_pin(key, args, pin):
    stale = ("a" if pin[0] != "a" else "b") + pin[1:]
    failure = subprocess.run(["dotnet", LIB, *(stale if x == pin else x for x in args)],
                             cwd=ROOT, capture_output=True, timeout=60)
    require(failure.returncode == 1 and b"incorrect SHA-256 pin" in failure.stderr and not failure.stdout,
            f"Expected pin rejection for {key}")


class Module(NamedTuple):
    name: str
    sources: tuple
    path: Path
    pin: str


def package_projects(work, manifests, native):
    # These libraries have overlapping namespaces. Keep the actual files
    # distinct and select dependencies per consumer, including both imports
    # of a dictionary client.
    rows = {}
    collections = "examples/collections/"
    predicates = collections + "predicates/"
    digits = "examples/fastid/"

    def register(key, **fields):
        require(key in manifests and key not in rows, f"Check package project {key}")
        rows[key] = dict(source=manifests[key], **fields)

    def flags(deps):
        return [arg for dep in deps for arg in ("--module", dep.path, dep.pin)]

    def pinned(args, deps):
        result = compile_project(*args)
        for dep in deps:
            reject_pin(args[-1], args, dep.pin)
        return result

    def seal(name, version, *parts, deps=(), direct=None):
        sources, files = [], []
        for part in parts:
            if part.endswith(".json"):
                sources.append(manifests[part])
                files.append(part)
            else:
                # Source-only inputs and previously registered parts contribute
                # to the module without registering another inventory row.
                sources.append(part)
                project = work / Path(part).name
                project.write_bytes((ROOT / part).read_bytes())
                project.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=project.name)))
                files.append(project)
        data = pinned(["pack", *flags(deps), name, *files], deps)
        doc = json.loads(data)
        require(doc["schema"] == f"give.module.v{version}" and doc["name"] == name,
                f"Expected {name} in give.module.v{version}, got {doc['name']} in {doc['schema']}")
        pin = sha256(data).hexdigest()
        path = work / (pin + ".json")
        path.write_bytes(data)
        fields = dict(kind="library", module=name, moduleSchema=doc["schema"], moduleSha256=pin)
        if deps:
            # Most chains import only the last dependency. A library
            # that imports two peers names both explicitly, in source scope.
            edges = [deps[-1]] if direct is None else direct
            expected = [dict(name=d.name, sha256=d.pin) for d in sorted(edges, key=lambda d: d.name)]
            require(doc["dependencies"] == expected,
                    f"Expected {name} dependencies {expected}, got {doc['dependencies']}")
            fields["dependencies"] = doc["dependencies"]
        for part in parts:
            if part.endswith(".json"):
                register(part, **fields)
        return Module(name, tuple(sources), path, pin)

    def compare(client, dependencies, *command):
        sources = [src for dep in dependencies for src in dep.sources]
        direct = compile_project(*command, *sources, client)
        args = [*command, *flags(dependencies), client]
        require(pinned(args, dependencies) == direct, f"Source and module results differ for {client}")
        return direct

    def imports(dependencies):
        return {src: dep.pin for dep in dependencies for src in dep.sources}

    page = seal("Give.Collections", 12, collections + "Page.gv.json")
    series = seal("Collections", 13, "Experiments/ArrayExamples/Series.gv.json")
    readings = collections + "readings/"
    station = seal("Readings", 28, readings + "History.gv.json", readings + "Station.gv.json", deps=[series])
    dictionary = seal("Collections", 15, collections + "Dictionary.gv.json")
    frozen = seal("FrozenCollections", 15, collections + "FrozenDictionary.gv.json")
    indexed = seal("Indexes", 49, collections + "IndexedDictionary.gv.json")
    direct = seal("FrozenCollections", 15, "Experiments/DictionaryExamples/Direct.gv.json")
    encoding = seal("Incursa.Encoding", 4, digits + "dictionary/Encoding.gv.json")
    helpers = seal("Give.Predicates", 19, predicates + "Predicates.gv.json")

    def package(client, deps, version, *options, read=None, dormant=()):
        data = compare(client, deps, "package", *options)
        exports = json.loads(data)["exports"]
        if options:
            require(sorted(exports) == sorted(options[1::2]), client)
        with TemporaryDirectory(dir=work) as folder:
            result = inspect(Path(folder), client, data, False)
            require(result["kind"] == "entry" and result["schema"] == f"give.entries.v{version}",
                    f"Expected a give.entries.v{version} package for {client}, got {result['kind']} in {result['schema']}")
            plan = Path(folder) / "plan.json"
            for entry in exports:
                route = json.loads(compile_project("inspect-route", plan, entry))
                require(route["entry"] == entry and route["version"] == result["schema"], entry)
                if read is not None:
                    proof = json.loads(compile_project("inspect-effects", plan, entry))
                    contract = proof["contract"]
                    expected = dict(name=read, inputs=["int"], output="int", effect="read",
                                    resource=None, groups=None, possible=entry not in dormant)
                    require(proof["packageSha256"].lower() == result["planSha256"] and
                            contract["export"] == entry and contract["operations"] == [expected], entry)
                    result.setdefault("readContracts", {})[entry] = proof["contractSha256"].lower()
        return dict(result, kind="package", imports=imports(deps), exports=exports)

    frontend = "Experiments/SelfHosting/"
    stack = seal("Give.Stacks", 49, collections + "Stack.gv.json")
    sequences = seal("Give.Sequences", 49, collections + "Sequences.gv.json")
    key = collections + "growth/ParcelDesk.gv.json"
    register(key, **package(manifests[key], [sequences, stack], 17, "--entry", "ParcelDesk.main"))
    batch = collections + "batches/"
    batch_station = seal("Station", 45, batch + "Station.gv.json")
    review = seal("Review", 46, batch + "Review.gv.json", deps=[batch_station])
    key = batch + "Office.gv.json"
    register(key, **package(manifests[key], [batch_station, review], 17, "--entry", "Office.main"))
    trivia = collections + "trivia/"
    token_rows = seal("Tokens", 47, trivia + "Tokens.gv.json")
    highlights = seal("Highlights", 48, trivia + "Highlights.gv.json", deps=[token_rows])
    key = trivia + "Layout.gv.json"
    register(key, **package(manifests[key], [token_rows, highlights], 17, "--entry", "Layout.main"))
    alternatives = "Experiments/ArrayChecks/alternatives/"
    lexemes = seal("Lexemes", 49, alternatives + "Lexemes.gv.json")
    reader = seal("Reader", 49, alternatives + "Reader.gv.json", deps=[lexemes])
    key = alternatives + "Analyze.gv.json"
    register(key, **package(manifests[key], [lexemes, reader], 17, "--entry", "Analyze.main"))
    parcels = "Experiments/ArrayChecks/parcels/"
    loads = seal("Loads", 49, parcels + "Loads.gv.json")
    pricing = seal("Price", 49, parcels + "Price.gv.json", deps=[loads])
    key = parcels + "Travel.gv.json"
    register(key, **package(manifests[key], [loads, pricing], 17, "--entry", "Travel.main"))
    assembly = collections + "assembly/"
    parts_library = seal("Parts", 49, assembly + "Parts.gv.json")
    totals = seal("Assembly", 49, assembly + "Assembly.gv.json", deps=[parts_library])
    key = assembly + "Estimate.gv.json"
    register(key, **package(manifests[key], [parts_library, totals], 17, "--entry", "Estimate.main"))
    buckets = seal("Give.Buckets", 49, collections + "Buckets.gv.json")
    sorter = seal("Sorter", 49, collections + "buckets/Sorter.gv.json", deps=[buckets])
    key = collections + "buckets/Dispatch.gv.json"
    register(key, **package(manifests[key], [buckets, sorter], 17, "--entry", "Dispatch.main"))
    receiving = collections + "receiving/"
    shipments = seal("Receiving", 49, receiving + "Receiving.gv.json", deps=[indexed])
    gate = seal("Gate", 49, receiving + "Gate.gv.json", deps=[indexed, shipments])
    key = receiving + "Dispatch.gv.json"
    register(key, **package(manifests[key], [indexed, shipments, gate], 17, "--entry", "Dispatch.main"))
    words = collections + "words/"
    names = seal("Words", 46, words + "Words.gv.json", deps=[indexed])
    key = words + "Tally.gv.json"
    register(key, **package(manifests[key], [indexed, names], 17, "--entry", "Tally.main"))
    key = collections + "ids/Weights.gv.json"
    register(key, **package(manifests[key], [indexed], 17, "--entry", "Weights.main"))
    key = words + "Occurrences.gv.json"
    register(key, **package(manifests[key], [indexed], 15, "--entry", "Occurrences.main"))
    movements = collections + "inventory/movements/"
    counts = seal("Inventory", 49, movements + "Inventory.gv.json", deps=[indexed])
    key = movements + "Restock.gv.json"
    register(key, **package(manifests[key], [indexed, counts], 17, "--entry", "Restock.main"))
    grouped = collections + "orders/"
    seal("Sales", 43, grouped + "Sales.gv.json")
    seal("Equipment", 43, grouped + "Equipment.gv.json")
    seal("Gauges", 45, collections + "gauges/Gauges.gv.json")
    receipts = seal("Receipts", 45, grouped + "Receipts.gv.json")
    key = grouped + "Register.gv.json"
    register(key, **package(manifests[key], [receipts], 17, "--entry", "Register.main"))
    orders = seal("Orders", 43, grouped + "Orders.gv.json")
    key = grouped + "Counter.gv.json"
    register(key, **package(manifests[key], [orders], 17, "--entry", "Counter.main"))
    radix = seal("Give.Radix", 21, "Experiments/TypesBcl/Radix/Radix.gv.json", "Experiments/TypesBcl/Radix/Hex.gv.json")
    strings = seal("Give.Json", 49, "Experiments/TypesBcl/Json/JsonStrings.gv.json", deps=[radix])
    key = "Experiments/TypesBcl/Json/LabelLine.gv.json"
    register(key, **package(manifests[key], [radix, strings], 20, "--entry", "LabelLine.main",
                            "--entry", "LabelLine.Label"))
    positions = seal("Give.Text", 5, "Experiments/TypesBcl/ScalarText/Positions.gv.json")
    text_deps = [stack, positions]
    lexer = seal("Frontend.Lexer", 49, frontend + "Lexer.gv.json", deps=text_deps, direct=text_deps)
    # Both stages import the lexer independently. Give.Text is transitive for each.
    lexical = [*text_deps, lexer]
    assembler = seal("Frontend.Assemble", 49, frontend + "Assemble.gv.json", deps=lexical, direct=[stack, lexer])
    parser = seal("Frontend.Parser", 49, frontend + "Parser.gv.json", deps=lexical, direct=[stack, lexer])
    for stage in (lexer, assembler, parser):
        doc = json.loads(stage.path.read_bytes())
        features = ["closedUnions"] if stage == lexer else ["countedStart", "closedUnions"]
        require(doc["profile"] == "give.module.v48" and doc["features"] == features,
                f"Expected {stage.name} profile v48 with {features}, got {doc['profile']} with {doc['features']}")
    key = frontend + "Frontend.gv.json"
    register(key, **package(manifests[key], [*lexical, assembler, parser], 20,
                            "--entry", "Frontend.Lex", "--entry", "Frontend.main"))

    inventory = collections + "inventory/"
    length = seal("Length", 4, inventory + "Length.gv.json")
    key = inventory + "Stock.gv.json"
    register(key, **package(manifests[key], [page, length], 19, "--entry", "Stock.main"))

    key = inventory + "grow/Stock.gv.json"
    register(key, **package(manifests[key], [series, length], 17, "--entry", "Stock.main"))

    reuse = inventory + "reuse/"
    stock = seal("Stock", 37, reuse + "Stock.gv.json", deps=[length, page], direct=[page, length])
    desk = seal("Desk", 37, reuse + "Desk.gv.json", deps=[page, length, stock])
    key = reuse + "Counter.gv.json"
    register(key, **package(manifests[key], [page, length, stock, desk], 19, "--entry", "Counter.main"))

    bins = inventory + "bins/"
    locations = seal("Locations", 4, bins + "Locations.gv.json")
    bin_libraries = [dictionary, length, locations]
    rack = seal("Stock", 38, bins + "Stock.gv.json", deps=bin_libraries, direct=bin_libraries)
    key = bins + "Desk.gv.json"
    register(key, **package(manifests[key], [*bin_libraries, rack], 17, "--entry", "Desk.main"))

    # Host applications have retained entries. Check the exact read contract
    # without supplying a grant or sending these packages to a numeric runner.
    desk = "Experiments/LibraryDesk/"
    shelf = seal("Bookshop.Shelf", 35, desk + "Shelf.gv.json")
    key = desk + "Desk.gv.json"
    register(key, **package(manifests[key], [shelf], 1, "--entry", "Bookshop.Desk.Order",
                            read="host.Bookshop.Shelf.OnHand"))
    key = desk + "Batch.gv.json"
    register(key, **package(manifests[key], [shelf], 1, "--entry", "Bookshop.Batch.Place"))
    museum = desk + "Museum/"
    tickets = seal("Museum.Tickets", 36, museum + "Tickets.gv.json", deps=[frozen])
    key = museum + "Counter.gv.json"
    register(key, **package(manifests[key], [frozen, tickets], 15, "--entry", "Museum.Counter.Quote",
                            read="host.Museum.Tickets.PartnerPrice"))

    shipping = "Experiments/ShippingQuote/"
    original = seal("Shipping", 4, shipping + "Weight.gv.json")
    edited = seal("Shipping", 4, shipping + "edited/Weight.gv.json")
    key = shipping + "Counter.gv.json"
    def quote(module):
        return package(manifests[key], [module], 9, "--record-entry", "Counter.Quote", read="host.Counter.Rate")
    first, second = quote(original), quote(edited)
    require(first["planSha256"] != second["planSha256"] and
            first["readContracts"] == second["readContracts"], "Tariff edit must preserve the carrier contract")
    register(key, **first, edited=second)
    key = shipping + "Projections.gv.json"
    register(key, **package(manifests[key], [original], 3, "--entry", "Counter.Label", "--entry", "Counter.Offered",
                            read="host.Counter.Rate", dormant=("Counter.Label",)))
    nested = shipping + "Nested/"
    carrier = seal("Carrier", 35, nested + "Carrier.gv.json")
    key = nested + "Desk.gv.json"
    entries = "Service Standard Extra Shared Fallback Total Audited".split()
    selectors = [option for name in entries for option in ("--entry", "Desk." + name)]
    register(key, **package(manifests[key], [carrier], 3, *selectors,
                            read="host.Carrier.Rate", dormant=("Desk.Service",)))

    # Pin the root so a source dependency's other public exports do not
    # become additional entry points in only one of the two builds.
    digit = ("--entry", "Incursa.FastDigits.Digit")
    for directory, deps in [("array", [series]), ("dictionary", [dictionary, encoding]),
                            ("frozen", [frozen, encoding])]:
        key = digits + directory + "/Alphabet.gv.json"
        register(key, **package(manifests[key], deps, 15, *digit))
    for name, version in [("BuildChecks", 1), ("RateChecks", 15)]:
        key = predicates + name + ".gv.json"
        register(key, **package(manifests[key], [helpers], version))

    key = readings + "Display.gv.json"
    register(key, **package(manifests[key], [series, station], 17, "--entry", "Display.main"))

    # Exercise alternative libraries without counting a client twice.
    for library, client, deps, version in [
        (page, "shared", [page], 10), (direct, "frozen", [direct, encoding], 15),
    ]:
        src = digits + client + "/Alphabet.gv"
        result = package(src, deps, version, *digit)
        rows[library.sources[0] + ".json"].update(client=src, clientSha256=result["planSha256"])

    for key, deps in [(collections + "Ordinals.gv.json", []), (predicates + "Colocated.gv.json", []),
                      (collections + "Progressions.gv.json", [helpers]),
                      (predicates + "ImportedOrdinals.gv.json", [helpers]),
                      (predicates + "RateLaws.gv.json", [helpers])]:
        source = manifests[key]
        wire = compile_project("proofs", source, *(src for dep in deps for src in dep.sources))
        model = json.loads(wire)
        path = work / "proofs.json"
        path.write_bytes(wire)
        require(model["schema"] == "give.theorems.v1" and model["theorems"] and
                compile_project("proofs", path) == wire, f"Theorem round trip failed for {key}")
        if deps:
            require(compare(source, deps, "project-check", "--package").strip() == b"PASS Give theorem library", key)
            register(key, imports=imports(deps))
        else:
            module = seal("Give.Collections", 19, key)
            require(module.path.read_bytes().endswith(b'"proofs":' + wire + b'}'), f"Sealed evidence differs for {key}")
        rows[key].update(kind="proof", schema=model["schema"], proofSha256=sha256(wire).hexdigest(),
                         theorems=[t["name"] for t in model["theorems"]])

    # These auxiliary packages exercise the libraries. Only the linked
    # scalar plan of each standalone client is a deployment candidate.
    def exercise(keys, client, deps, version, *selectors):
        result = package(client, deps, version, *selectors)
        label = client.name if isinstance(client, Path) else client
        for key in keys:
            rows[key].update(client=label, clientSha256=result["planSha256"])

    # Use the existing desk against a second implementation of Stock.
    key = bins + "frozen/Stock.gv.json"
    lookup = [frozen, length, locations]
    indexed = seal("Stock", 38, key, deps=lookup, direct=lookup)
    exercise([key], manifests[bins + "Desk.gv.json"], [*lookup, indexed], 17, "--entry", "Desk.main")
    for caller in ("Desk", "order/Order"):
        key = bins + f"supply/{caller}.gv.json"
        register(key, **package(manifests[key], [*lookup, indexed], 17, "--entry", "Desk.main",
                                read="host.Desk.Supplier"))

    # The two Locations modules have different authority. Compile the same
    # consumers with each exact closure and retain both sets of evidence.
    typed_owner = seal("Locations", 39, bins + "typed/Locations.gv.json")
    indexed_owner = seal("Locations", 41, bins + "typed/frozen/Locations.gv.json")
    counter = bins + "typed/Counter.gv.json"
    for suffix, maps, owner in [("typed/", dictionary, typed_owner), ("typed/frozen/", frozen, indexed_owner)]:
        deps = [maps, length, owner]
        stock_key = bins + suffix + "Stock.gv.json"
        stock = seal("Stock", 38, stock_key, deps=deps, direct=deps)
        closure = [*deps, stock]
        exercise([stock_key], manifests[bins + "Desk.gv.json"], closure, 17, "--entry", "Desk.main")
        positions = package(manifests[counter], closure, 17, "--entry", "Counter.main")
        if maps == dictionary:
            register(counter, **positions)
        else:
            rows[counter]["indexed"] = positions
            supplier = bins + "supply/Desk.gv.json"
            alternative = package(manifests[supplier], closure, 17, "--entry", "Desk.main",
                                  read="host.Desk.Supplier")
            require(alternative["readContracts"] == rows[supplier]["readContracts"], supplier)
            rows[supplier]["typed"] = alternative

    # Distinct picks need only equality. Pin the original owner without
    # importing the ordinal or any of the stock and supplier libraries.
    sets = seal("Give.Sets", 29, collections + "sets/Set.gv.json")
    key = collections + "sets/Picking.gv.json"
    register(key, **package(manifests[key], [sets, typed_owner], 17, "--entry", "Picking.main"))

    def scalar_link(key, deps, scalar_version):
        source = manifests[key]
        root = deps[-1]
        data = pinned(["link", *flags(deps[:-1]), root.path, root.pin, key], deps)
        with TemporaryDirectory(dir=work) as folder:
            row = inspect(Path(folder), source, data, native)
        require(row["schema"] == f"give.scalar.v{scalar_version}", key)
        return dict(row, module=root.name, moduleSha256=root.pin, imports=imports(deps))

    def linked(key, deps, entry, package_version, scalar_version):
        result = package(manifests[key], deps, package_version, "--entry", entry)
        register(key, **scalar_link(key, deps, scalar_version), packageSha256=result["planSha256"])

    # Console consumers are hosted even with purely numeric helpers.
    console = "examples/learn/ConsoleLibrary/"
    steps = seal("Lesson.Steps", 4, console + "Steps.gv.json")
    for name in ("Show", "Report", "Ask"):
        key = console + name + ".gv.json"
        client = manifests[key]
        direct = compile_project("console-plan", "--source", *steps.sources, client)
        document = pinned(["console-plan", *flags([steps]), client], [steps])
        require(direct == document, f"Console source and pin differ for {client}")
        with TemporaryDirectory(dir=work) as folder:
            result = inspect(Path(folder), client, document, native)
        require(result["kind"] == "entry", client)
        register(key, **result, imports=imports([steps]))

    # Check the editable and sealed entry packages for each lesson
    # before running the linked numeric plans.
    tiles = "examples/learn/TileShop/"
    packing = seal("TileShop.Packing", 5, tiles + "Packing.gv.json")
    for name in ("Warehouse", "Till"):
        linked(tiles + name + ".gv.json", [packing], f"TileShop.{name}.main", 10, 13)

    units = "examples/learn/Temperature/"
    thermal = seal("ThermalUnits", 5, units + "ThermalUnits.gv.json")
    for name in ("Reading", "Difference"):
        linked(units + name + ".gv.json", [thermal], f"{name}NominalClient.main", 3, 1)

    studio = "examples/learn/LabelStudio/"
    sheets = seal("Studio.Sheets", 20, studio + "Sheets.gv.json")
    for client in ("PrintCost", "SheetCount", "Serial/SheetCount"):
        linked(studio + client + ".gv.json", [sheets], f"{Path(client).name}.main", 3, 7)

    calendar = "Experiments/IncursaCompatibility/CalendarShift"
    billing = "Experiments/IncursaCompatibility/Pinned/"
    for stem, diagnostic in [("Float", "GV2003: Unknown Give type 'double'."),
                             ("Nullable", "MS1001: Unexpected character U+003F.")]:
        key = calendar + "/Probes/" + stem + ".gv.json"
        probe = subprocess.run(["dotnet", LIB, "project-plan", key], cwd=ROOT, capture_output=True, timeout=60)
        errors = [line.split(": error ", 1)[1] for line in probe.stderr.decode().splitlines() if ": error " in line]
        require(probe.returncode == 1 and not probe.stdout and set(errors) == {diagnostic}, key)
        register(key, kind="rejected", reason=diagnostic)

    parts = projects(calendar, "Gregorian Units")
    gregorian = seal("Incursa.Gregorian", 5, parts[0])
    units = seal("Incursa.Units", 5, parts[1])
    exercise(parts, calendar + "/Schedule.gv", [gregorian, units], 10,
             "--entry", "Schedule.Apply", "--entry", "Schedule.Built", "--entry", "Schedule.Choose",
             "--record-entry", "Schedule.Window")
    cycles = seal("Billing.Cycles", 22, billing + "Cycles.gv.json", deps=[gregorian])
    statements = seal("Billing.Statements", 22, billing + "Statements.gv.json", deps=[gregorian, cycles])
    linked(billing + "Client.gv.json", [gregorian, cycles, statements], "Subscriptions.main", 10, 13)

    postage = "examples/refinements/Postage/"
    rates = seal("Postage", 21, postage + "Rates.gv.json")
    linked(postage + "Upgrade.gv.json", [rates], "Shop.main", 3, 7)

    http = "Experiments/TypesBcl/Http"
    protocol = projects(http, "Protocol Request Headers")
    methods = seal("Give.Http", 9, *protocol)
    exercise(protocol, http + "/Inspect.gv", [methods], 11,
             "--entry", "Inspect.Greeting", "--entry", "Inspect.Method", "--entry", "Inspect.Pair",
             "--entry", "Inspect.FieldName", "--record-entry", "Inspect.Lookup")

    binary = "Experiments/TypesBcl/Binary"
    fields = seal("Give.Binary", 4, binary + "/TextFields.gv.json")
    linked(binary + "/LabelPage.gv.json", [fields], "LabelPage.main", 20, 20)
    words = seal("Give.Binary", 5, binary + "/Wrapping.gv.json")
    key = binary + "/Pulse.gv.json"
    register(key, **scalar_link(key, [words], 13))

    text = "Experiments/TypesBcl/ScalarText"
    cursor = seal("Give.Text", 21, text + "/Cursor.gv.json")
    linked(text + "/checks/FirstField.gv.json", [cursor], "FirstField.main", 20, 20)
    chars = "Experiments/TypesBcl/Characters/"
    characters = seal("Give.Characters", 7, chars + "Characters.gv", chars + "Search.gv")
    ordinal, fields = projects(text, "Ordinal Fields")
    strings = seal("Give.Text", 22, ordinal, fields, deps=[characters])
    linked(text + "/checks/Key.gv.json", [characters, strings], "Key.main", 16, 18)

    # Keep Key on the original two-part pin. Only the substring callers
    # need the extended Give.Text module, with the same direct dependency.
    search = seal("Give.Text", 22, *strings.sources, text + "/Substring.gv.json", deps=[characters])
    # Find takes a record argument, so only the standalone scalar link applies.
    key = text + "/checks/Find.gv.json"
    register(key, **scalar_link(key, [characters, search], 18))
    key = text + "/checks/SearchText.gv.json"
    register(key, **package(manifests[key], [characters, search], 16,
                            "--entry", "SearchText.First", "--entry", "SearchText.Has", "--entry", "SearchText.Last"))

    # This independent implementation has the same namespace as the full library.
    key = text + "/import-repro/Import.gv.json"
    minimal = seal("Give.Text", 22, key, deps=[characters])
    probe = work / "Before.gv"
    probe.write_text("namespace Client;\nimport Give.Text;\npublic string Key(string text) { return Before(text, '='); }\n")
    exercise([key], probe, [characters, minimal], 16, "--entry", "Client.Key")
    require(rows.keys() == set(SCOPED), f"Check scoped routes: {sorted(rows.keys() ^ set(SCOPED))}")
    return rows


def inputs(source, types, loop):
    # Dispatch, Restock, Freight, Orders and Savings take the trip count
    # first. Fare puts it after express and zone. Keep boundary cases on
    # the other inputs even when a counted loop is present.
    trip = 2 if source == "Experiments/NumericHost/examples/Fares.gv" else 0
    rng = random.Random(source)
    small = [-17, -4, -3, -2, -1, 0, 1, 2, 3, 4, 5, 7, 10, 14, 16, 17, 31, 32, 33, 63, 64, 65, 80]
    edges = [-2**63, -2**63+1, -2**53-1, -2**31-1, -2**31, -2**31+1, 2**31-2, 2**31-1,
             2**31, 2**53+1, 2**63-2, 2**63-1]

    def row(values):
        return ",".join(map(str, values))

    boundaries = {
        "sbyte": [-129, -128, 127, 128], "byte": [255, 256],
        "short": [-32769, -32768, 32767, 32768], "ushort": [65535, 65536],
        "uint": [2**32-1, 2**32], "ulong": [2**63, 2**64-1, 2**64],
        "char": [0xd7ff, 0xd800, 0xdfff, 0xe000, 0x10ffff, 0x110000],
    }

    def choices(i):
        if types[i] in ("bool", "bit"):
            return [0, 1]
        return small if loop and i == trip else small + edges + boundaries.get(types[i], [])

    for n in small + ([] if loop else edges):
        yield row(n & 1 if t in ("bool", "bit") else n for t in types)
    for _ in range(96):
        yield row(rng.choice(choices(i)) for i in range(len(types)))
    for i, t in enumerate(types):
        for n in ([-1, 0, 1, 2] if t in ("bool", "bit") else small + edges + boundaries.get(t, [])):
            if loop and i == trip and 80 < n < 2**31:
                continue
            yield row(n if i == j else 1 for j in range(len(types)))
    yield from ("", "--1", "9223372036854775808", row([3] * (len(types)+1)), "1" * 2049, row([1] * len(types)))


def inspect(work, source, document, native):
    plan = work / "plan.json"
    plan.write_bytes(document)
    digest = sha256(document).hexdigest()
    result = dict(schema=json.loads(document)["schema"], planSha256=digest)
    check = subprocess.run(["dotnet", LIB, "explain-plan", plan], capture_output=True, cwd=ROOT, timeout=60)
    if check.returncode:
        message = check.stderr.decode().strip()
        require(check.returncode == 1 and not check.stdout, (source, message))
        if result["schema"].startswith("give.entries.") and "Entry packages require a host" in message:
            return dict(result, kind="entry", reason=message)
        require("GV3010" in message and result["schema"].startswith("give.scalar."), (source, message))
        return dict(result, kind="scalar", reason=message)
    report = json.loads(check.stdout)
    require(report["schema"] == "give.lowering.v1", (source, report["schema"]))
    api = report["api"]
    require(api["planSha256"] == digest, f"Plan pin changed for {source}")
    kind = report["strategy"]
    if kind in ("record-pipeline", "segment-pipeline"):
        target = work / "cil"
        compile_project("compile-plan", "--target", "cil", plan, target)
        require(report["targets"] == ["cil"] and json.loads((target / "api.json").read_bytes()) == api,
                f"Pipeline deployment differs from inspection for {source}")
        for filename, key in ((api["assembly"] + ".dll", "assemblySha256"), ("Monad.Runtime.dll", "runtimeSha256")):
            require(sha256((target / filename).read_bytes()).hexdigest() == api[key], (source, filename))
        return dict(result, kind=kind, imageSha256=api["assemblySha256"])
    require(kind == "checked-numeric" and set(report["targets"]) == {"cil", "wasm"}, (source, kind))
    raw = list(inputs(source, api["leaves"], "iteration" in report["numeric"]))
    payload = "\r\n".join(raw).encode()
    reference = run("dotnet", HOST, plan, data=payload)
    expected = reference.decode().splitlines()
    require(len(raw) == len(expected), f"Missing reference rows for {source}")
    for reply in expected:
        status, value = reply.split(",")
        require(status in ("0", "1", "2", "3", "4", "5") and
                (value == "0" if status != "0" else value == str(int(value))), (source, reply))
    with redirect_stdout(sys.stderr):
        require(api["schema"] in ("give.numeric.v1", "give.numeric.v2"), api["schema"])
        deploy(work, plan, zip(raw, expected), api["leaves"], native, api["schema"], batch_host=HOST)
    require(json.loads((work / "jit/api.json").read_bytes()) == api, f"Published API changed for {source}")
    return dict(result, kind=kind, rows=len(raw), inputsSha256=sha256(payload).hexdigest(),
                outputsSha256=sha256(reference).hexdigest(), outcomes=Counter(x.split(",")[0] for x in expected))


def export_cil(folder, key, document, row):
    # A numeric transport refusal does not rule out a typed C# export.
    command, version = EXPORTS[key]
    target = folder / "typed"
    compile_project("build-" + command, folder / "plan.json", target)
    api = json.loads((target / "api.json").read_bytes())
    plan = json.loads(document)["body"]["exports"][0]["plan"]
    types = {s["activity"]["id"]: s["activity"]["type"] for s in plan["steps"]}
    assembly = "GiveRecords" if command == "record" else "GiveWriter"
    dll = assembly + ".dll"
    require(row["kind"] == "scalar" and api["schema"] == f"give.{command}-cil.v{version}" and
            api["assembly"] == assembly and api["method"] == "Run" and
            api["input"] == types[1] and api["output"] == types[plan["result"]] and
            api["planSha256"] == row["planSha256"] and
            {p.name for p in target.iterdir()} == {dll, "api.json"} and
            sha256((target / dll).read_bytes()).hexdigest() == api["assemblySha256"], key)
    row["typedExport"] = api


def inventory(work, native, manifests, legacy):
    for key, profile in legacy.items():
        require(compile_project("project-check", key).decode().strip() == "PASS " + profile, key)
    modules, clients = build_modules(work, manifests)
    results = package_projects(work, manifests, native)
    require(results.keys().isdisjoint(modules.keys() | clients.keys()), "Conflicting project roles")
    for key, source in sorted(manifests.items()):
        if key in results:
            continue
        row = results[key] = dict(source=source)
        if key in modules:
            row.update(modules[key])
            continue
        if key in clients:
            name, path, pin = clients[key]
            row.update(module=name, moduleSha256=pin)
            args = ("link", path, pin, key)
            document = compile_project(*args)
            reject_pin(key, args, pin)
        else:
            require(key in STANDALONE, f"No standalone route for {key}")
            document = compile_project("project-plan", key)
        print(source, file=sys.stderr)
        with TemporaryDirectory(dir=work) as folder:
            row.update(inspect(Path(folder), source, document, native))
            if key in EXPORTS:
                export_cil(Path(folder), key, document, row)
    require(results.keys() == manifests.keys(), "Incomplete project inventory")
    for _, _, clients in LOOP_MODULES:
        for key in clients:
            expected = "checked-numeric" if key == "examples/fares/Trip.gv.json" else "scalar"
            require(results[key]["kind"] == expected, f"Review numeric lowering for {key}")
    return dict(legacyProfiles=legacy, manifests=results, counts=Counter(r["kind"] for r in results.values()),
                rowsPerTarget=sum(r.get("rows", 0) for r in results.values()),
                numericTargets=["checked", "jit", "wasm"] + (["aot"] if native else []))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--aot", action="store_true", help="Include Native AOT with JIT and Wasm.")
    mode.add_argument("--check-manifests", action="store_true", help="Check source files and routes without building.")
    mode.add_argument("--check-packages", action="store_true",
                      help="Build and verify scoped projects, including source and pinned imports.")
    parser.add_argument("--no-build", action="store_true", help="Reuse current Release builds of Library and NumericHost.")
    options = parser.parse_args()
    manifests, legacy = source_projects()
    if options.check_manifests:
        print(f"PASS routes for {len(manifests)} Give v3 projects and {len(legacy)} legacy profiles")
        sys.exit(0)
    if not options.no_build:
        for project in ("Library", "NumericHost"):
            run("dotnet", "msbuild", ROOT / "Experiments" / project / (project + ".csproj"), "-restore", "-t:Build",
                "-p:Configuration=Release", "-m:1", "-nr:false", "-v:q", "-nologo")
    with TemporaryDirectory(prefix="give-projects-") as directory:
        if options.check_packages:
            scoped = package_projects(Path(directory), manifests, native=False)
            rows = sum(result.get("rows", 0) for result in scoped.values())
            print(f"PASS {len(scoped)} scoped projects, {rows} numeric rows per target")
        else:
            print(json.dumps(inventory(Path(directory), options.aot, manifests, legacy), indent=2, sort_keys=True))
