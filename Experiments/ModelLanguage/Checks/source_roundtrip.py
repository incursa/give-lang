# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Round-trip real collection clients through the checked model tool.

Usage: python3 -B Experiments/ModelLanguage/Checks/source_roundtrip.py LIBRARY_DLL MODEL_DLL
"""

from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory


ROOT = Path(__file__).resolve().parents[3]
CASES = (
    ("Shipping", "columns", "give.entries.v15", ("Shipping.main", "Shipping.Receive"),
     ("examples/collections/Dictionary.gv", "Experiments/CollectionContracts/Shipping.gv")),
    ("Stops", "lengths", "give.entries.v17", ("Transit.Arrival",),
     ("Experiments/ArrayExamples/Series.gv", "Experiments/CollectionContracts/Stops.gv")),
    ("KeyedRows", "columns", "give.entries.v15", ("Bays.Read", "Bays.Quantity", "Bays.Uneven"),
     ("Experiments/CollectionContracts/KeyedRows.gv", "Experiments/CollectionContracts/BayLabels.gv")),
    ("Readings", "columns", "give.entries.v15", ("Board.Temperature", "Board.Advisory"),
     ("Experiments/CollectionContracts/Readings.gv", "Experiments/CollectionContracts/StationBoard.gv")),
)


def run(dll, *args, ok=True, error=None):
    result = subprocess.run(("dotnet", str(dll), *map(str, args)), cwd=ROOT,
                            stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=False)
    if (result.returncode == 0) != ok:
        raise AssertionError(f"{dll.name} {args}: exit {result.returncode}: "
                             f"{result.stderr.decode(errors='replace')}")
    if error is not None and error not in result.stderr:
        raise AssertionError(f"Expected {error!r}, got {result.stderr!r}")
    return result.stdout


def check(library, model):
    with TemporaryDirectory(prefix="give-model-source-") as folder:
        folder = Path(folder)
        for name, profile, schema, entries, sources in CASES:
            opts = [item for entry in entries for item in ("--entry", entry)]
            original = run(library, "package", *opts, *(ROOT / s for s in sources))
            if not original.startswith((f'{{"schema":"{schema}"').encode()):
                raise AssertionError(f"{name}: unexpected checked package version")
            source = folder / f"{name}.json"
            binary = folder / f"{name}.gmb"
            text = folder / f"{name}.gasm"
            restored = folder / f"{name}.restored.json"
            reencoded = folder / f"{name}.reencoded.gmb"
            source.write_bytes(original)
            run(model, profile, source, binary)
            run(model, profile, binary, text)
            run(model, profile, text, restored)
            run(model, profile, text, reencoded)
            if restored.read_bytes() != original or reencoded.read_bytes() != binary.read_bytes():
                raise AssertionError(f"{name}: model changed canonical package or binary")
            # A nearby profile and a forged binary header must fail closed.
            run(model, "numeric", source, folder / f"{name}.wrong.gmb", ok=False)
            damaged = bytearray(binary.read_bytes())
            damaged[4] = 1
            forged = folder / f"{name}.forged.gmb"
            forged.write_bytes(damaged)
            run(model, profile, forged, folder / f"{name}.forged.json", ok=False)
            print(f"PASS {name}: {schema}, {profile}, JSON/GMB/GASM exact")

        # There is no assembly spelling for an edge to another nominal owner.
        collections = ROOT / "examples/collections"
        stock = collections / "inventory"
        data = run(library, "package", "--entry", "Stock.main", collections / "Page.gv",
                   stock / "Length.gv", stock / "Stock.gv")
        if not data.startswith(b'{"schema":"give.entries.v19"'):
            raise AssertionError("Stock lost its private field owner")
        source = folder / "Stock.json"
        source.write_bytes(data)
        for profile, suffix in (("owned", "gasm"), ("records", "gmb"), ("folds", "json")):
            output = folder / f"Stock.rejected.{suffix}"
            stdout = run(model, profile, source, output, ok=False, error=b"field owned by a different unit")
            if output.exists() or stdout:
                raise AssertionError(f"{profile} wrote an unsupported representation")
        print("PASS Stock protects nested field owners before conversion")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        raise SystemExit(__doc__)
    check(Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve())
