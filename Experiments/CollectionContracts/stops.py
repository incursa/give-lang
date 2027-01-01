# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Keep the three empty factories explicit when testing nested Series calls."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import re
from tempfile import TemporaryDirectory

from check import HERE, LIB, execute, require
from guarded import SERIES, SERIES_PIN
from readings import replay


def arrivals(scalar):
    for station, minutes, platform, delay in [
        ("東京", 5, "🚆", 7), ("", 0, "", 0), ("Hill", 2147483647, "C", 1), ("Dock", -2147483648, "D", -1)
    ]:
        for index in (-1, 0, 1, 2):
            query = dict(index=str(index), station=station, minutes=str(minutes), platform=platform, delay=str(delay))
            args = [dict(type="Query", fields=query)] if scalar else list(query.values())
            entry = "Transit.main" if scalar else "Transit.Arrival"
            if index == 1 and not -2147483648 <= minutes + delay <= 2147483647:
                yield entry, args, 0, None, "Overflow"
            else:
                result = {0: "Park [A] 4 min", 1: f"{station} [{platform}] {minutes + delay} min"}
                yield entry, args, 0, result.get(index, "closed [] 0 min"), None


def check(folder, omit):
    module = folder / "Collections.module"
    packed = execute(LIB, "pack", "Collections", SERIES)
    require(sha256(packed).hexdigest() == SERIES_PIN, "Series module changed")
    module.write_bytes(packed)
    client = folder / "Stops.gv"
    (folder / "Stops.gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=client.name)))
    inferred = (HERE / client.name).read_text(encoding="utf-8")
    # A round trip back to the fully annotated fixture is an independent
    # control. Empty Start() has no input evidence in either spelling.
    kinds = iter(("Stop", "Stop", "Stop", "string", "string", "int", "int", "string", "int"))
    explicit, count = re.subn(r"\b(Push|Read)\(", lambda m: f"{m[1]}<{next(kinds)}>(", inferred)
    require(count == 9 and inferred.count("Start<") == 3, "unexpected Series calls")

    def compile_client(text):
        client.write_text(text, encoding="utf-8")
        entry = ["--entry", "Transit.Arrival"]
        direct = execute(LIB, "package", *entry, SERIES, client)
        sealed = execute(LIB, "package", "--module", module, SERIES_PIN, *entry, client)
        require(direct == sealed, "source and pinned packages differ")
        return sealed, execute(LIB, "link", module, SERIES_PIN, client)

    plans = compile_client(explicit)
    if omit:
        actual = compile_client(inferred)
        require(actual == plans, "inference changed package or scalar bytes")
        plans = actual
    package, scalar = folder / "Transit.package", folder / "Transit.scalar"
    package.write_bytes(plans[0])
    scalar.write_bytes(plans[1])
    replies = replay(package, arrivals(False)) + replay(scalar, arrivals(True), "--scalar", "Transit.main")
    print("PASS Transit", "inferred" if omit else "explicit", replies, "replies")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--omit", action="store_true", help="compare nested Push and Read with explicit calls")
    args = parser.parse_args()
    with TemporaryDirectory() as directory:
        check(Path(directory), args.omit)
