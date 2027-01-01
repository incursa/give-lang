# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check the checkout compiler independently of the single-image harness."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
TOOL = HERE.parent / "OfflineKit/Tool/bin/Release/net10.0/give.dll"


def invoke(*args, refusal=None):
    result = subprocess.run(["dotnet", TOOL, *args], stdin=subprocess.DEVNULL,
                            capture_output=True, timeout=240)
    if refusal:
        assert result.returncode in (1, 2) and refusal in result.stderr.decode(), (args, result.stderr)
    else:
        assert result.returncode == 0, (args, result.stdout[-500:], result.stderr[-500:])
    return result.stdout


def check(root, native):
    source = root / "Calculator.gv"
    shutil.copyfile(HERE / "Helper.gv", source)
    plan = root / "calculator.json"
    plan.write_bytes(invoke("plan", "--duplex", source))
    digest = hashlib.sha256(plan.read_bytes()).hexdigest()
    flags = ["--duplex", "--allow-get", "price"]
    targets = ["wasm", "cil"] + (["aot"] if native else [])
    original = root / "from source"
    original.mkdir()
    for target in targets:
        invoke("compile", "--target", target, *flags, source, original / target)
    source.unlink()
    for target in targets:
        invoke("compile-plan", "--target", target, *flags, plan, root / target)
        first, second = [json.loads((folder / target / "api.json").read_bytes()) for folder in (original, root)]
        for api, folder in [(first, original), (second, root)]:
            assert api["modelSha256"] == digest and api["target"] == target
            assert api["imageSha256"] == hashlib.sha256((folder / target / api["file"]).read_bytes()).hexdigest()
        assert first["contract"] == second["contract"] and first["cilSha256"] == second["cilSha256"]
        if target != "aot":
            assert first["imageSha256"] == second["imageSha256"]
    print("PASS source and reopened model with the caller removed", *targets, flush=True)
    if native:
        subprocess.run(["node", "--single-threaded", HERE / "parity.mjs", root], check=True, timeout=180)

    missing = root / "refused"
    for target in ["cil", "aot", "wasm"]:
        for options, reason in [([], "Missing or incompatible"), (["--duplex"], "--allow-get"),
                                (["--duplex", "--allow-get", "stock"], "Only GET stock"),
                                (["--duplex", "--allow-get", "http://localhost"], "symbolic GET")]:
            invoke("compile-plan", "--target", target, *options, plan, missing, refusal=reason)
            assert not missing.exists()
    invoke("compile-plan", "--target", "cil,wasm", *flags, plan, missing, refusal="one of cil")
    bad = root / "unsupported.json"
    document = json.loads(plan.read_bytes())
    document["schema"] = "give.entries.v999"
    bad.write_text(json.dumps(document), encoding="utf8")
    invoke("compile-plan", "--target", "wasm", *flags, bad, missing, refusal="Unsupported entry package")
    assert not missing.exists()
    invoke("compile-plan", "--target", "wasm", *flags, plan, root / "wasm", refusal="MS5299")
    assert (root / "wasm/GiveProgram.wasm").read_bytes() == (original / "wasm/GiveProgram.wasm").read_bytes()
    print("PASS explicit grants, profile isolation, refusal before publication and existing output")

    invoke("compile", "--target", "wasm", HERE.parent / "OfflineKit/Starter/Hello.gv", root / "ordinary")
    assert {p.name for p in (root / "ordinary").iterdir()} == {"GiveConsole.wasm", "GiveConsole.mjs", "api.json"}
    invoke("compile", "--target", "wasm", "--duplex", HERE / "Notice.gv", root / "notice")
    notice = json.loads((root / "notice/api.json").read_bytes())
    assert [op["resource"] for op in notice["contract"]["operations"]] == ["stdout"]
    invoke("compile", "--target", "wasm", "--duplex", "--allow-get", "stock", HERE / "Stock.gv", root / "stock")
    stock = json.loads((root / "stock/api.json").read_bytes())
    assert stock["contract"]["operations"][0]["endpoint"] == "stock"
    print("PASS default Console artifacts, write-only program and unrelated GET")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--aot", action="store_true", help="Build both native images and run the three-target comparison")
    with tempfile.TemporaryDirectory(prefix="give duplex ") as folder:
        check(Path(folder), parser.parse_args().aot)
