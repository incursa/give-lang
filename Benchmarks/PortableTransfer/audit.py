"""Offline allocation admission and replay. Never launches a Give workload."""
import gzip
import hashlib
from itertools import product
import json
import os
from pathlib import Path
import platform
from statistics import median
import sys
import subprocess

HERE = Path(__file__).resolve().parent
SIDES = ("src", "phase29")
ORDER = ("A-src", "A-phase29", "B-phase29", "B-src")
CASES = {
    "Growth.Newest": "713cede181c219cb0028be1033e3c30ed1acb9eb9c8149d0940a485fabc0a2c4",
    "Reuse.Run": "ed59d9f7f1f86f3cd950c8c81793455686593406dca0f585e37e0543aa319b9f",
    "Growth.Size": "8e579ad5a38eb6e9892cb81d4d3478c5768a4b7fb24098f3166c92a5ed3087e3",
    "Shared.Newest": "aa5b9ca834946b1f1fb3fa39c288d15d5d1b4e56339f2d17b54a9d311a3f4b89",
}
PATCHES = {
    "stage27": "3787b7274c7ee8a4654014379bd312134cde1cb1fd20b3ba9f82e531386ee9ba",
    "phase28": "af6d0ee1dc76ebe79cf0723abfb9c32c9d6caef1f378a2289b9c3e1f461cce32",
    "phase29": "7e1a3e164998fccfd6090dc34a21443523eabb7d94b5a2fe9e7f82ab3b501c19",
}


def require(ok, label):
    if not ok:
        raise ValueError(label)


def guard():
    hold = Path(os.environ["GIVE_LAB_HOLD"])
    require(hold.is_absolute() and hold.parent.is_dir() and not os.path.lexists(hold), "HOLD")


def sha(data):
    return hashlib.sha256(data).hexdigest()


def digest(p):
    return sha(p.read_bytes())


def sources():
    return {k: digest(HERE / k) for k in ("Transfer.csproj", "Program.cs", "Shared.gv",
                                        "Reuse.gv", "run.sh", "Protocol.md", "audit.py")}


def inputs(root):
    require({k: digest(root / (k + ".patch")) for k in PATCHES} == PATCHES, "patch identity")
    require(digest(root / "base.tar") == "7edd032714bb9f9abe679a62798c1afc8f19b88dc65879503288f7a0c07b233c",
            "base archive")
    feed = {p.name: digest(p) for p in (root / "feed").glob("*.nupkg")}
    for k in SIDES:
        require(feed == json.loads((root / k / "Benchmarks/ScoreCapture/packages.json").read_bytes()), "feed")
    return feed


def answer(route, n):
    if route == "Reuse.Run":
        a, b = 0, 100
        for i in range(n):
            if i % 2:
                a, b = a + 1, a + 10
        return 100 * a + b
    cells = [3 * i for i in range(n)]
    if route == "Growth.Size":
        return len(cells)
    return cells[-1] if cells else -1


def validate(data):
    require(data["sources"] == sources() and data["patches"] == PATCHES, "sources")
    require(data["order"] == list(ORDER), "arm order")
    base, after = [data["artifacts"][k] for k in SIDES]
    require(base.keys() == after.keys(), "deployment")
    changed = {k for k in base if base[k] != after[k]}
    require(changed == {"Monad." + name + suffix for name in ("Compiler", "MapExecution", "Computation")
                        for suffix in (".dll", ".pdb")}, "host drift")
    require(base["Series.gv"] == "25e2b3c61501c4c812d44cb3683a2a685aaaa03c360cd7c64a4f8a0cceb20e49"
            and base["Growth.gv"] == "f3c8a913768b2f00547511495f551a5386f661eb7200b5e5d75025097cde3fa7",
            "growth sources")
    for label in SIDES:
        records = data["checks"][label]
        require(len(records) == 32, "missing cases")
        for i, (route, pin) in enumerate(CASES.items()):
            plan = data["plans"][route].encode()
            require(sha(plan) == pin and json.loads(plan)["exports"] == [route], route)
            eligible = route == "Growth.Size" or (route == "Growth.Newest" and label == "phase29")
            require(records[8*i] == dict(route=route, plan=pin, bytes=len(plan), eligible=int(eligible)), route)
            rows = records[8*i+1:8*i+8]
            require(rows[0] == rows[-1] and rows[3] == rows[-2], "retained state")
            for r, n in zip(rows, [0, 1, 2, 17, 512, 17, 0], strict=True):
                require(r["route"] == route and r["n"] == n and r["answer"] == answer(route, n), "answer")
                require(r["visits"] == (0 if route == "Reuse.Run" else n), "cursor")
                used = r["Used"]
                require(used["Iterations"] == n and r["OutputUsed"] == 4 and
                        r["DataPeak"] == used["DataBytes"], "work")
                limits = [("slot", used["Slots"]), ("iteration", n),
                          ("data byte", r["DataPeak"]), ("output byte", 4)]
                require([(f["Resource"], f["Limit"]) for f in r["failures"]] ==
                        [(k, v-1) for k, v in limits if v] and
                        all(f["OutputUsed"] == 0 for f in r["failures"]), "failure work")
                require(r["Truncated"] == (n == 512) and (r["count"] == 4096) == (n == 512), "recording")
    for a, b in zip(*(data["checks"][k] for k in SIDES), strict=True):
        if "eligible" not in a:
            require(a == b, ("logical, failure or trace drift", a["route"], a["n"]))


def read(root, arm):
    work = root / "parity1"
    require(not (work / (arm + ".err")).read_bytes(), arm)
    return list(map(json.loads, (work / (arm + ".jsonl")).read_bytes().splitlines()))


def prepare(root):
    work = root / "parity1"
    guard()
    sdk = subprocess.check_output(["dotnet", "--version"], text=True).strip()
    guard()
    cpu = subprocess.check_output(["sysctl", "-n", "machdep.cpu.brand_string"], text=True).strip()
    require(sdk == "10.0.302", "SDK")
    data = dict(patches=PATCHES, sources=sources(), feed=inputs(root), order=list(ORDER),
                checks={k: read(root, k) for k in SIDES}, plans={},
                host=dict(sdk=sdk, cpu=cpu, os=platform.mac_ver()[0], arch=platform.machine(), runtime="10.0.16",
                          processors=1, tiered=False), artifacts={})
    for route in CASES:
        a, b = [(work / ("plans-" + k) / (route + ".json")).read_bytes() for k in SIDES]
        require(a == b, "package mismatch")
        data["plans"][route] = a.decode()
    for k in SIDES:
        folder = root / ("bin-" + k)
        data["artifacts"][k] = {str(p.relative_to(folder)): digest(p) for p in folder.rglob("*") if p.is_file()}
    validate(data)
    return data


def stats(data):
    validate(data)
    cases = list(product(CASES, (17, 512), (True, False)))
    raw = data["allocation"]
    require(set(raw) == set(ORDER) and all(len(rows) == len(cases) for rows in raw.values()), "samples")
    result = []
    for i, (route, n, prepared) in enumerate(cases):
        values = {}
        for arm in ORDER:
            row = raw[arm][i]
            require((row["route"], row["n"], row["prepared"]) == (route, n, prepared), "case drift")
            count = 8 if n == 17 else 1
            require(row["count"] == count and len(row["samples"]) == 12 and
                    all(isinstance(x, int) and x > 0 for x in row["samples"] +
                        [row["read"], row["bind"], row["first"]]), "allocation counters")
            v = [x / count for x in row["samples"][3:]]
            values[arm] = dict(low=min(v), median=median(v), high=max(v),
                               read=row["read"], bind=row["bind"], first=row["first"])
        deltas = [values[p + "-phase29"]["median"] - values[p + "-src"]["median"] for p in "AB"]
        result.append(dict(route=route, n=n, prepared=prepared, bytes=values, deltas=deltas))
    return result


def main():
    guard()
    action, where, *pins = sys.argv[1:]
    path = Path(where)
    if action == "inputs":
        inputs(path)
        return
    if action == "check":
        prepare(path)
        return
    if action == "pack":
        data = prepare(path)
        data["allocation"] = {arm: read(path, arm) for arm in ORDER}
        stats(data)
        path = path / "allocation.json.gz"
        guard()
        with path.open("xb") as stream:
            stream.write(gzip.compress(json.dumps(data, sort_keys=True, separators=(",", ":")).encode(), mtime=0))
        print(digest(path), file=sys.stderr)
    else:
        require(action == "replay" and pins == [digest(path)], "archive pin")
        data = json.loads(gzip.decompress(path.read_bytes()))
    print(json.dumps(stats(data), sort_keys=True, separators=(",", ":")))


if __name__ == "__main__":
    main()
