# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run the same CSV requests on the checked, JIT and Node/Wasm quote hosts.

Build Library and NumericHost in Release, then pass --plans the directory from
check.py --out. Supply --jit and/or --wasm to reuse compiled application folders.
Only --aot DIR runs an existing native GiveApp. No target is published here.
"""
import argparse
from hashlib import sha256
from itertools import product
import json
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory

from check import HERE, LIB, ROOT, require, run

HOST = HERE.parent / "NumericHost"
CHECKED = HOST / "bin/Release/net10.0/GiveApp.dll"
LOW, HIGH = -(2**31), 2**31 - 1


def expected(units, stock, price):
    # The integer cells were already decoded before any business rule runs.
    if units <= 0 or stock < 0 or price < 0:
        return "4,0"
    if stock < units:
        return "0,-1"
    # Python integers give us the exact result before checking the output range.
    amount = units * price
    return "1,0" if amount > HIGH else f"0,{amount}"


def quotes():
    for row in product((LOW, -1, 0, 1, 2, 3, 65535, HIGH),
                       (LOW, -1, 0, 1, 2, 3, 65535, HIGH),
                       (LOW, -1, 0, 1, 2, 9, HIGH)):
        yield ",".join(map(str, row)), expected(*row)
    for units in (2, 3, 46341, 65535, HIGH):
        for price in (HIGH // units, HIGH // units + 1):
            for stock in (units - 1, units):
                yield f"{units},{stock},{price}", expected(units, stock, price)


def invalid():
    # Valid i64 carriers outside the declared i32 range, even on dormant paths.
    for value in (LOW - 1, HIGH + 1, -(2**63), 2**63 - 1):
        for index in range(3):
            fields = [3, 2, 1]
            fields[index] = value
            yield ",".join(map(str, fields)), "5,0"
    for row in ("", "1,2", "1,2,3,4", "1,2,", "1,2,+", "1,2,3 ", "1,2,3\0", "1,2,３",
                "1,2,9223372036854775808", "1,2,-9223372036854775809", "1,1,2".zfill(2049)):
        yield row, "5,0"
    # Resynchronize after an oversized line and accept a final line without LF.
    yield "+03,04,5", "0,15"


def digest(path):
    return sha256(path.read_bytes()).hexdigest()


def manifest(folder):
    return json.loads((folder / "api.json").read_bytes())


def managed(work, kernel):
    # Same compiled-host switch as NumericHost/publish.py. All four cells are signed.
    (kernel / "PublishedCells.g.cs").write_text(
        'internal static class PublishedCells { internal const string Unsigned = "0000"; }\n')
    output = work / "jit"
    feed = work / "empty"
    feed.mkdir()
    run("build", HOST / "NumericHost.csproj", "-c", "Release", "-m:2", "-nr:false",
        "--artifacts-path", work / "obj", "--source", feed, "-p:NuGetAudit=false",
        "-p:UseAppHost=false", f"-p:KernelDir={kernel}", "-o", output)
    shutil.copyfile(kernel / "api.json", output / "api.json")
    return output


def verify(work, args):
    plan = args.plans / "numeric.json"
    portable = args.plans / "portable.json"
    denied = work / "denied"
    run(LIB, "compile-plan", "--target", "cil,wasm", portable, denied, reject=b"GV3010:")
    require(not denied.exists(), "rejected byte record left a numeric target")
    run(CHECKED, portable, reject=b"Batch I/O requires")
    kernel = work / "kernel"
    run(LIB, "compile-plan", "--target", "cil,wasm", plan, kernel)
    api = dict(schema="give.numeric.v1", assembly="GiveNumeric", type="Give.Generated.Numeric",
               method="Run", wasmExport="run", input="record.QuoteInput.units.int.stock.int.price.int",
               leaves=["int"] * 3, output="int", planSha256=digest(plan),
               assemblySha256=digest(kernel / "GiveNumeric.dll"), wasmSha256=digest(kernel / "GiveNumeric.wasm"))
    require(manifest(kernel) == api, "unexpected quote ABI")
    jit = args.jit or managed(work, kernel)
    wasm = args.wasm or kernel
    if not args.wasm:
        shutil.copyfile(HOST / "run.cjs", wasm / "run.cjs")
    require(manifest(jit) == api and digest(jit / "GiveNumeric.dll") == api["assemblySha256"], "JIT mismatch")
    require(manifest(wasm) == api and digest(wasm / "GiveNumeric.wasm") == api["wasmSha256"], "Wasm mismatch")
    # Inspect the module itself as well as its manifest and CSV adapter.
    subprocess.run(["node", "-e", """
const assert = require("node:assert/strict");
const mod = new WebAssembly.Module(require("node:fs").readFileSync(process.argv[1]));
assert.deepEqual(WebAssembly.Module.imports(mod), []);
assert.deepEqual(WebAssembly.Module.exports(mod), [{name: "run", kind: "function"}]);
const {run} = new WebAssembly.Instance(mod).exports;
assert.equal(run.length, 3);
assert.deepEqual(run(2n, 1n, 2147483647n), [0, -1n]);
assert.deepEqual(run(2n, 2n, 2147483647n), [1, 0n]);
""", wasm / "GiveNumeric.wasm"], check=True)
    hosts = {"checked": ["dotnet", CHECKED, plan], "JIT": ["dotnet", jit / "GiveApp.dll"],
             "Wasm": ["node", wasm / "run.cjs"]}
    if args.aot:
        require(manifest(args.aot) == api, "AOT manifest mismatch")
        hosts["AOT"] = [args.aot / "GiveApp"]

    for label, rows in [("quotes", list(quotes())), ("framing", list(invalid()))]:
        raw, answers = zip(*rows)
        data = "\r\n".join(raw).encode()
        for name, command in hosts.items():
            result = subprocess.run(command, cwd=ROOT, input=data, capture_output=True, check=True)
            outputs = result.stdout.decode().splitlines()
            require(len(outputs) == len(rows), (name, label, len(rows), len(outputs)))
            for request, answer, actual in zip(raw, answers, outputs):
                require(answer == actual, (name, label, request, answer, actual))
        print("PASS", label, len(rows), "rows each on", ", ".join(hosts))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)

    def directory(arg):
        return Path(arg).resolve()

    parser.add_argument("--plans", required=True, type=directory)
    parser.add_argument("--jit", type=directory)
    parser.add_argument("--wasm", type=directory)
    parser.add_argument("--aot", type=directory, help="run a trusted, previously built native GiveApp")
    options = parser.parse_args()

    with TemporaryDirectory() as temp:
        verify(Path(temp), options)
