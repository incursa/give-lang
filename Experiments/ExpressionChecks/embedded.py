# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Library advice must be invisible to compilation, portable encodings and hosts."""
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from block_models import HOST
from indexing import ROOT, LIBRARY, TOOL, check, run, source

CARDS = ROOT / "examples/learn/Cards.gv"
MARKER = "// give.syntax details json"
VALUES = [-2**31, *range(-4, 17), 2**31-2, 2**31-1]


def artifact(folder, program):
    path = source(folder, "Cards", program)
    return tuple(run("dotnet", LIBRARY, command, path) for command in ("project-plan", "package"))


def verify(folder, invalid):
    program = CARDS.read_text(encoding="utf-8")
    if invalid:
        program = program.replace("10}}", "10}},")
    scalar, package = artifact(folder, program)
    for replacement in ("", "// plain", "// give.syntax other json", "// give.syntax details unknown.dialect"):
        check(artifact(folder, program.replace(MARKER, replacement)) == (scalar, package),
              ("advice changed executable bytes", replacement))
    check(json.loads(package)["schema"] == "give.entries.v4", "unexpected entry representation")
    model, assembly, compact, replay, encoded = [
        folder / ("Cards." + ext) for ext in ("json", "gasm", "gmb", "back.json", "back.gmb")]
    model.write_bytes(package)
    run("dotnet", TOOL, "owned", model, assembly, reject="text profile")
    check(not assembly.exists(), "profile mismatch left an artifact")
    for before, after in ((model, assembly), (assembly, compact), (compact, replay), (replay, encoded)):
        run("dotnet", TOOL, "text", before, after)
    check(replay.read_bytes().strip() == package.strip() and encoded.read_bytes() == compact.read_bytes(),
          "noncanonical embedded string")
    requests = "".join(json.dumps(dict(entry="Cards.main", args=[str(n)], id=str(n))) + "\n" for n in VALUES)
    for mode in (["--checked"], []):
        rows = [json.loads(line) for line in run("dotnet", HOST, "--serve", replay, "--workers", "4",
                                                *mode, data=requests.encode()).splitlines()]
        check(len(rows) == len(VALUES) and {int(r["id"]) for r in rows} == set(VALUES), "missing result")
        for row in rows:
            n = int(row["id"])
            value, error = None, None
            if n == 2**31 - 1:
                error = "Overflow"
            else:
                body = json.dumps({"name": "🎟️", "next": n + 1, "earned": n >= 10}, indent=2, ensure_ascii=False)
                if invalid:
                    body = body[:-2] + ",\n}"
                value = '{"card":' + body + '}'
            check((row["value"], row["failure"]) == (value, error)
                  and not row["calls"] and row["publication"] is None, row)


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        for invalid in (False, True):
            folder = Path(directory) / ("invalid" if invalid else "valid")
            folder.mkdir()
            verify(folder, invalid)
    print("PASS", 2 * len(VALUES), "Cards results per mode, warning-only JSON, identical plans and both model encodings")
