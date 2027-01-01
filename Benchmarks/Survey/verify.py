"""Audit the inventory, driver results and cross-target work from this archive."""
import hashlib
import json
import os
from pathlib import Path
import statistics

from run import ROOT, OUT, LOG, cases


def require(condition, label):
    if not condition:
        raise ValueError(label)


def read(path):
    return json.loads(Path(path).read_bytes())


def output(key):
    return read(OUT / f"{key}.out")


def verify():
    os.chdir(ROOT)
    inventory = {}
    for line in Path(__file__).with_name("inventory.txt").read_text().splitlines():
        family, *entries = line.split()
        inventory[family] = entries
    folders = {p.name for p in Path("Benchmarks").iterdir()
               if p.is_dir() and p.name not in ("Survey", "__pycache__")}
    projects = {str(p) for p in Path("Experiments").glob("*Bench") if p.is_dir()}
    require(set(inventory) == folders | projects | {"compare.py"}, "family coverage")
    commands = cases()
    last = {row["name"]: row for row in map(json.loads, LOG.read_text().splitlines())}
    for family, entries in inventory.items():
        require(entries and set(entries) <= commands.keys(), family)
    failures = [key for key, cmd in commands.items()
                if key not in last or last[key]["code"] or last[key]["command"] != cmd]
    require(not failures, f"Missing, failed or changed commands {failures}")

    # Check recorded results across the six common sizes and both deployments.
    wasm = read("tmp/wasm/node.json")
    native = read("tmp/native/evidence.json")
    aot = read((OUT / "nativeaot.out").read_text().strip())
    require(set(wasm["oracle"]) == set(native["A"]), "sweep coverage")
    for size, oracle in wasm["oracle"].items():
        require(oracle["pair"] == (oracle["left"] + oracle["right"]) % (1 << 32), size)
        for arm in native["A"][size].values():
            require(arm["checked"]["pair"] == oracle["pair"], size)
        arms = [c for c in aot["cases"] if c["track"] == "A" and str(c["args"][2]) == size]
        require({c["runtime"] for c in arms} == {"jit", "aot"}, size)
        require(all(c["expected"]["pair"] == oracle["pair"] for c in arms), size)
    answer = wasm["oracle"]["8000000"]["pair"]
    require(answer == 2918781402, "pair oracle")
    for name in ("cpu", "rebuilt"):
        data = output(name)
        for arm, runs in data["rows"].items():
            for row in runs:
                raw = row["raw"]
                require(raw.get("pair", raw.get("checksum")) == answer, arm)
            values = [ms for row in runs for ms in row["ms"]]
            require(len(values) == 14 and statistics.median(values) == data["summary"][arm], arm)
    require(output("stagecheck")["ok"] and output("stagecheck")["cases"] == 10, "stage")
    require(output("audit")["status"] == "passed", "harness audit")
    require(len(output("shapes")["graphs"]) == len(output("tasks")["graphs"]) == 11, "Task Bench")
    for name in ("matchedaudit", "partitionaudit"):
        row = output(name)
        require(row["status"] == "checked" and row["artifacts_rehashed"] and not row["warnings"], name)
    require(read(OUT / "matched-check.json")["runtime"] == "10.0.16", "runtime")
    require(len(output("appmatrix")["files"]) == 3, "file parity")
    require(output("appmatrix")["dedup"]["checkedPortArchives"] == 144, "archive parity")
    return dict(families=len(folders), projects=len(projects), drivers=len(commands),
                checkedPair=answer, sweepSizes=list(wasm["oracle"]), inventory=inventory,
                stdoutSha256={k: hashlib.sha256((OUT / f"{k}.out").read_bytes()).hexdigest()
                              for k in commands})


if __name__ == "__main__":
    result = verify()
    (OUT / "verified.json").write_text(json.dumps(result, indent=2) + "\n")
    print({k: v for k, v in result.items() if k not in ("inventory", "stdoutSha256")})
