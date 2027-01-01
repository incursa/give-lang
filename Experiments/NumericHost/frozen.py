# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check the numeric host from a frozen reader, with independent values and failures."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import shutil
from tempfile import TemporaryDirectory

from check import GIVE, ROOT, require, run

SOURCE = ROOT / "Experiments/NumericHost/examples/Pages.gv"
SIZE = 4 << 20
MAX = (1 << 31) - 1
STATUS = {1: "Overflow", 3: "Bounds", 4: "Contract", 5: "InvalidValue"}


def expected(mode, n):
    if mode == 2:
        if not 0 <= n <= SIZE:
            return 3, 0
        return (0, n) if n <= 1 << 20 else (5, 0)
    if mode == 3 and n < 0:
        return 4, 0
    if mode == 4:
        return (0, SIZE + n) if n <= MAX - SIZE else (1, 0)
    if mode == 5:
        # Two bytes on each side of the boundary between private RVA fields.
        return 0, {31: 0, 32: 62}.get(n, 126)
    if mode < 0:
        return (0, 255) if n == 0 else (5, 0)
    if 0 <= n < SIZE:
        return 0, n // 65536
    return (3 if mode in (1, 3) else 5), 0


def verify(work, native):
    data = work / "frozen"
    pin = run(GIVE, "freeze", SOURCE, data).decode().strip()
    explanation = json.loads(run(GIVE, "explain-frozen", data, pin))
    api = explanation["api"]
    require(api["leaves"] == ["int", "int"] and api["output"] == "int" and
            api["readerSha256"] == pin and api["tableSha256"] == (data / "table.sha256").read_text() and
            api["planSha256"] == sha256((data / "reader.json").read_bytes()).hexdigest(), "reader identity")
    require(explanation["numeric"]["iteration"]["backEdges"] == 1, "expected one reader loop")
    edges = {-1 - MAX, -1, 0, 1, 31, 32, 33, 65535, 65536, 1 << 20, (1 << 20) + 1,
             SIZE - 1, SIZE, SIZE + 1, MAX - SIZE, MAX - SIZE + 1, MAX}
    edges.update(range((2 << 20) - 4, (2 << 20) + 4))
    rows = [(mode, n) for mode in range(-1, 6) for n in sorted(edges)]
    requests = "".join(json.dumps([str(mode), str(n)]) + "\n" for mode, n in rows).encode()
    cells = [expected(*row) for row in rows]
    truth = [{"ok": False, "error": STATUS[code]} if code else {"ok": True, "value": str(value)}
             for code, value in cells]
    for options in (["--checked"], []):
        lines = run(GIVE, "frozen", data, pin, *options, data=requests).splitlines()
        require([json.loads(line) for line in lines] == truth, f"reader mismatch with {options}")

    targets = ["jit", "wasm"] + (["aot"] if native else [])
    for target in targets:
        out = work / target
        run(GIVE, "publish-frozen", data, pin, target, out)
        require(json.loads((out / "api.json").read_bytes()) == api, f"{target} changed deployment")
        require(not list(out.glob("Monad.*")), "unexpected interpreter dependency")
        if target != "aot":
            file, digest = (("GiveNumeric.dll", "assemblySha256") if target == "jit" else
                            ("GiveNumeric.wasm", "wasmSha256"))
            require(sha256((out / file).read_bytes()).hexdigest() == api[digest], "installed image")
    # The deployed hosts have no access to the original table or the reader.
    shutil.rmtree(data)
    payload = "".join(f"{mode},{n}\n" for mode, n in rows).encode() + b"1,2147483648\n1\n5,0"
    replies = [f"{code},{value}" for code, value in cells] + ["5,0", "5,0", "0,126"]
    for target in targets:
        out = work / target
        cmd = ["node", out / "run.cjs"] if target == "wasm" else [out / "GiveApp"]
        actual = run(*cmd, data=payload).decode().splitlines()
        require(len(actual) == len(replies), f"{target} row count")
        for i, (observed, wanted) in enumerate(zip(actual, replies)):
            require(observed == wanted, f"{target} row {i} gave {observed}, expected {wanted}")
    print(f"PASS frozen Pages, {len(rows)} checked and guided rows, {len(replies)} per " +
          "/".join(targets) + ", limits, early exit, typed faults and independent publication")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--aot", action="store_true")
    with TemporaryDirectory() as temp:
        verify(Path(temp), parser.parse_args().aot)
