"""Check the authorized Calendar deployments. The check verb always uses zero trials."""
import argparse
import json
import os
from pathlib import Path
import platform
import subprocess

from reconstruct import HERE, need, paired, reconstruct, retest, schedule, sha
from campaign import CONTROLS

BASE = retest.PREFIX
CAND = "candidate/aot/Measure"
BIN = {"baseline": BASE, "candidate": CAND, "native": "tmp/matched/civil/native",
       "cs-aot": "tmp/matched/civil/cs-aot/Measure"}
HOST = "edd412a2cf1a0e5ccc44c7649d5dbf23af85dc3deba68008c9c998328342bfd6"
DLL = "99c2d6a43cf1d8972c75f2c92b7b831bcbd95283a23cf98926ab5b1a14d0e764"
IL = "candidate/build/bin/Measure/release_osx-arm64/"
DEPLOY = {
    CAND: "eb37b5adf1625b40a002283af70770afe966d7ec1e1f79017568d8ca18fb7c7e",
    CAND + ".dSYM/Contents/Resources/DWARF/Measure": "eca92ba545eb5ec13e2898cf6b1a7fbbcb9394774089bc6dfc242d93b0f43c30",
    IL + "Measure.dll": HOST, IL + "GiveNumeric.dll": DLL, "candidate/kernel/GiveNumeric.dll": DLL,
    "candidate/plan.json": "84472d40f50e319781c5c61e332e5d5c720b1237eb2b59a7f989b308de46febf",
    "candidate/kernel/api.json": "f67daddcfee1d3ddacaa30d669ced6d84a8fec14b4e0504f7efd368652af0db1",
    "candidate/proof.json": "368744796ad25f5b7efc9442788f7a1b332784c0567467b4a59951506e6632e8",
}
BUILD = {
    "production.patch": "0b3bba1fd6976d02e47adf20428b20a2704604d3d94357869bce97858ff863b4",
    "production/Experiments/Library/NumericTarget.cs": "560f181d595b6d7e5373bb46aaf58871d1d376625d7cfb366ded74156021df45",
    "production/Experiments/Library/NumericTarget.Exclusions.cs": "84fb13e96c17ff3cbd7cf752e9696c9fb18cae492f93dcf69b374efaa2088091",
    "compiler/bin/Library/release/Monad.Library.dll": "98d83b4203be4dfdb3881d3ccb9cc725a63e99a368d8fbadba97348c6be395f0",
}
ENV = dict(CONTROLS, PATH="/usr/bin:/bin", LANG="C", TMPDIR="../temp/")


def guard():
    path = Path(os.environ["GIVE_LAB_HOLD"])
    need(path.is_absolute() and path.parent.is_dir() and not os.path.lexists(path), "HOLD")


def save(path, obj):
    with path.open("xb") as stream:
        stream.write(paired.original.encode(obj))


def host():
    return dict(cpu=subprocess.check_output(["/usr/sbin/sysctl", "-n", "machdep.cpu.brand_string"],
                                            text=True).strip(), os=platform.platform(), cpus=os.cpu_count())


def snapshot(lab):
    guard()
    record = reconstruct(lab)
    root = lab.parent
    need(all(sha(root / p) == v for p, v in BUILD.items()), "compiler drift")
    need(all(sha(lab / p) == v for p, v in DEPLOY.items()), "candidate drift")
    need(all(os.access(lab / path, os.X_OK) for path in BIN.values()), "deployment permissions")
    need(DEPLOY[CAND] != record["files"][BASE], "identical deployment")
    for path, digest in paired.baseline()["files"].items():
        if path.startswith(("Benchmarks/Matched/Host/", "Benchmarks/Matched/Give/civil.")):
            need(sha(root / "production" / path) == digest, "host or source drift")
    packages = json.loads((root / "production/Benchmarks/ScoreCapture/packages.json").read_bytes())
    for pattern in ("feed/*.nupkg", "packages/*/10.0.16/*.nupkg"):
        need({p.name: sha(p) for p in root.glob(pattern)} == packages, "offline packs")
    info = json.loads((lab / "candidate/kernel/api.json").read_bytes())
    for k, suffix in (("plan", "plan.json"), ("assembly", "kernel/GiveNumeric.dll"),
                      ("wasm", "kernel/GiveNumeric.wasm")):
        need(info.pop(k + "Sha256") == sha(lab / "candidate" / suffix), "kernel pin")
    pins = retest.read(paired.HERE / "evidence.json.gz")["pins"]["domains"]["civil"]["new"]
    need(info == pins["api"], "ABI")
    proof = json.loads((lab / "candidate/proof.json").read_bytes())["checks"]
    need((len(proof), sum(x["proven"] for x in proof)) == (14, 13), "proof drift")
    guard()
    current = host()
    need(all(record["host"][k] == v for k, v in current.items()), "host drift")
    guard()
    sdk = subprocess.check_output(["dotnet", "--version"], text=True).strip()
    need(sdk == record["host"]["sdk"], "SDK")
    return dict(schema="give.calendar.inputs.v1", archive=record, deployment=DEPLOY, build=BUILD,
                sourceTar="6cf12589406f6a65ccae9f6c2400196d772ddcbc7bb2acd7e4c3c3d2bb188295",
                tree="5833ae9cc62e9903bd6006103e205e43814b5ea4", feed=packages, env=ENV,
                tools={p: sha(HERE / p) for p in ("admission.py", "reconstruct.py", "Protocol.md")})


def command(case, role, check):
    args = retest.command(case, "aot" if role in ("candidate", "baseline") else role, check)
    return [BIN[role], *args[1:]]


def validate(row, case, role, check):
    args = command(case, role, check)
    need(row["argv"] == args and row["role"] == role, "wrong deployment or order")
    arm = "aot" if role in ("candidate", "baseline") else role
    return retest.verify(dict(row, arm=arm, argv=retest.command(case, arm, check)), case, arm, check)


def execute(lab, case, role, check):
    argv = command(case, role, check)
    row = dict(case=case, role=role, argv=argv)
    try:
        proc = subprocess.run(argv, cwd=lab, env=ENV, capture_output=True, text=True, timeout=90)
        row.update(code=proc.returncode, stdout=proc.stdout, stderr=proc.stderr)
    except (OSError, subprocess.TimeoutExpired) as ex:
        row.update(code=None, error=str(ex), stdout=(getattr(ex, "stdout", None) or b"").decode(errors="replace"),
                   stderr=(getattr(ex, "stderr", None) or b"").decode(errors="replace"))
    return row


def check(lab):
    inputs = snapshot(lab)
    dest = lab / "checks"
    guard()
    dest.mkdir()
    guard()
    save(dest / "inputs.json", inputs)
    for i, (case, role) in enumerate(schedule()["checks"]):
        guard()
        row = execute(lab, case, role, True)
        guard()
        save(dest / f"{i:02}.json", row)
        validate(row, case, role, True)
        print("verified", case, role, flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("lab", type=Path)
    check(parser.parse_args().lab.resolve())
