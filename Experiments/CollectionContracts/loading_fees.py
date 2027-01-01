# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare the same Give pricing logic with build-time and runtime table creation."""
import argparse
import json
from hashlib import sha256
from pathlib import Path
import re
from tempfile import TemporaryDirectory

from check import DICT, HERE, LIB, execute, require
from readings import replay
from shipping import PIN, RUNNER


def quotes(runtime, scalar):
    fees = {"pickup": 0, "street": 3, "covered": 7}
    maximum = 2147483647
    for zone, minutes in [
        ("pickup", maximum), ("street", 10), ("covered", 0), ("covered", maximum // 7),
        ("covered", maximum // 7 + 1), ("street", -1), ("pickup", -1),
        ("", 0), ("Street", 5), ("🚚", 1), ("absent", -1),
    ]:
        # Missing zones return before validating the duration.
        due, error = -1, None
        if zone in fees:
            due = fees[zone] * minutes
            if minutes < 0:
                error = "Contract"
            elif due > maximum:
                error = "Overflow"
        # Add scans 0 + 1 + 2 prior keys. Find stops at the first match.
        lookup = list(fees).index(zone) + 1 if zone in fees else len(fees)
        visits = lookup + (3 if runtime else 0)
        args = [dict(type="Request", fields=dict(zone=zone, minutes=str(minutes)))] if scalar else [zone, str(minutes)]
        yield "Loading.main" if scalar else "Loading.Quote", args, visits, None if error else str(due), error


def check(folder, before):
    module = folder / "Collections.module"
    packed = execute(LIB, "pack", "Collections", DICT)
    require(sha256(packed).hexdigest() == PIN, "Dictionary pin changed")
    module.write_bytes(packed)
    client = folder / "LoadingFees.gv"
    (folder / "LoadingFees.gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=client.name)))
    source = (HERE / client.name).read_text(encoding="utf-8")
    original = source.replace("Add(", "Add<string, int>(").replace("GetOr(", "GetOr<string, int>(")
    require(original != source, "expected inferred calls in the example")
    declaration = "private const Dictionary<string, int> Rates = Build();"
    require(original.count(declaration) == 1 and original.count("(Rates,") == 1, "expected one constant use")
    runtime_source = original.replace(declaration, "").replace("(Rates,", "(Build(),")

    def package(text, budget, *sources, reject=None):
        client.write_text(text, encoding="utf-8")
        return execute(LIB, "package", "--const-iterations", str(budget), "--entry", "Loading.Quote",
                       *sources, client, reject=reject)

    def plans(text, budget):
        direct = package(text, budget, DICT)
        pinned = package(text, budget, "--module", module, PIN)
        require(direct == pinned, "source and pinned packages differ")
        return direct, execute(LIB, "link", module, PIN, client)

    package(original, 2, DICT, reject="GV2080")
    for runtime, text in ((False, original), (True, runtime_source)):
        budget = 0 if runtime else 3
        compiled = plans(text, budget)
        calls = list(re.finditer(r"\b(Add|GetOr)<string, int>", text))
        require(len(calls) == 4, "expected three Add calls and one GetOr")
        shorter = text
        for call in calls:
            single = text[:call.start()] + call[1] + text[call.end():]
            shorter = shorter.replace(call[0], call[1], 1)
            if before and not runtime and call[1] == "GetOr":
                package(single, budget, DICT, reject="GV2084")
            else:
                require(package(single, budget, DICT) == compiled[0], ("single omission", call.start()))
        if not runtime:
            require(shorter == source, "did not recover the original example")
            if not before:
                package(source, 2, DICT, reject="GV2080")
        if before and not runtime:
            package(shorter, budget, DICT, reject="GV2084")
            shorter = shorter.replace("GetOr(", "GetOr<string, int>(")
        require(plans(shorter, budget) == compiled, "combined omissions changed plans")
        require(plans(shorter.replace("string", "text"), budget) == compiled, "text alias changed plans")

        retained, scalar = folder / "Loading.package", folder / "Loading.scalar"
        retained.write_bytes(compiled[0])
        scalar.write_bytes(compiled[1])
        count = replay(retained, quotes(runtime, False))
        count += replay(scalar, quotes(runtime, True), "--scalar", "Loading.main")
        request = dict(type="Request", fields=dict(zone="street", minutes="10"))
        require(json.loads(execute(RUNNER, scalar, "-", data=json.dumps(request).encode())) == "30", "standalone fee")
        print("PASS Loading", "runtime" if runtime else "const", count, "replies, standalone and pin parity")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--before", action="store_true", help="reproduce the old constant lookup refusal")
    args = parser.parse_args()
    with TemporaryDirectory() as directory:
        check(Path(directory), args.before)
