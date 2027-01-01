# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise a repeated lookup and update with a fixed managed heap budget."""

import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[2]
TOOL = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
FOLDER = ROOT / "examples/collections"
CALLER = FOLDER / "words/Occurrences.gv"
ENTRY = "Occurrences.main"


def run(*args, data=b"", failure=None, timeout=120):
    env = dict(os.environ, DOTNET_GCHeapHardLimit="20000000",
               DOTNET_PROCESSOR_COUNT="2", DOTNET_DbgEnableMiniDump="0")
    result = subprocess.run(["dotnet", TOOL, *map(str, args)], cwd=ROOT, env=env, input=data,
                            capture_output=True, timeout=timeout)
    if failure is not None:
        if result.returncode != 1 or result.stdout or failure not in result.stderr:
            raise RuntimeError((args, result.returncode, result.stdout[:100], result.stderr[:200]))
    elif result.returncode or result.stderr:
        raise RuntimeError((args, result.returncode, result.stderr[:500]))
    return result.stdout


def check(work, large):
    index = FOLDER / "IndexedDictionary.gv"
    module = work / "indexes.json"
    module.write_bytes(run("pack", "Indexes", index))
    pin = sha256(module.read_bytes()).hexdigest()
    linked = "--module", module, pin
    entry = work / "scans.json"
    entry.write_bytes(run("package", "--entry", ENTRY, *linked, CALLER))
    if entry.read_bytes() != run("package", "--entry", ENTRY, index, CALLER):
        raise RuntimeError("Loading a pinned index changed the plan")

    run("component", "test", ENTRY, *linked, CALLER)
    prefix = "component", "run", ENTRY, *linked
    run(*prefix, "--iteration-limit", 4095, CALLER, "-", data=b'"4096"\n', failure=b"iteration")
    run(*prefix, "--call-limit", 1, CALLER, "-", data=b'"4096"\n', failure=b"call")
    # Keep the same inputs, but count them independently with plain integers.
    for n in (32_768, 2_000_000) if large else (32_768,):
        expected = sum(1 for i in range(n) if i * 7 % 256 == 3)
        timeout = 600 if n == 2_000_000 else 120
        component = run(*prefix, "--call-limit", 50_000_000, "--iteration-limit", 250_000_000,
                        CALLER, "-", data=json.dumps(str(n)).encode(), timeout=timeout)
        if json.loads(component) != str(expected):
            raise RuntimeError((n, component, expected))
        for method in ("--interpret", "--immutable"):
            value = run("run-columns", method, entry, n, timeout=timeout)
            if value != f"{expected}\n".encode():
                raise RuntimeError((n, method, value, expected))
        print(f"PASS {n} scans, {expected} hits, checked / prepared / in-memory CIL", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--large", action="store_true", help="also run two million scans in each engine")
    with TemporaryDirectory(prefix="give-repeated-") as directory:
        check(Path(directory), parser.parse_args().large)
