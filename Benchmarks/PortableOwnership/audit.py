"""Slot 27 offline preflight. Only the separate allocation verb can read allocation counters."""
import gzip
import hashlib
import json
import os
from pathlib import Path
import platform
from statistics import mean, median, stdev
import subprocess
import sys

HERE = Path(__file__).resolve().parent
SIDES = {"base": "stage35b", "candidate": "runtime31A"}
ORDER = ["base", "candidate", "candidate", "base"]
TREES = ["b49a6ad152823b4652802b7e6793e5cfbe7b6395", "5f25027a8af28da97a7e023313307fa8097ff5ae"]
PATCHES = {
    "base.tar": "7edd032714bb9f9abe679a62798c1afc8f19b88dc65879503288f7a0c07b233c",
    "stage27.patch": "3787b7274c7ee8a4654014379bd312134cde1cb1fd20b3ba9f82e531386ee9ba",
    "stage35b.patch": "c08925f444c32d66c151c252994124a70453eb651504c633313ea56732a956d2",
    "runtime31A.patch": "faedf012f5bd6e7409dd68a94d838b01561b6b3958ab9be6e10a1c07f09d9d20",
}
PLANS = {
    "Marks.Latest": "74a0010e8fd0a91df331221a14839dff899e66f718a1eee036ccaa8499fbbdcf",
    "Direct.Run": "47f3306cfe13dcf0afe6cda293416364f7ae15271fe9a09c2227b7bef915d38b",
    "Reuse.Run": "ed59d9f7f1f86f3cd950c8c81793455686593406dca0f585e37e0543aa319b9f",
    "Boundary.EchoChar": "eb9c98c7535acfb2678cc50932b7b3f516b7bb4694a9375ff248c9bbf1c23cf0",
    "Boundary.EchoBit": "bb5cb416a323506f580b6be7e15967aee8b9f1946b7f0fa4b09ec7bf51b81c1e",
    "Boundary.EchoInt": "2d3a2af77fd2b6a4437e8277e273f6b06f17d54f5914e001bed17ca3ceca15a2",
    "Marks.Pick": "fa5f239deb7c144749b16ce91e4abc682f33e77f67aea367bd1fcc30c2fcd23c",
    "Trap.Run": "49d3a376b312fe1b5b70c0efd852770279399e48e2feaa320a9b5def7c2d47b1",
}
SIZES = {k: [17, 512] for k in ("Marks.Latest", "Direct.Run", "Reuse.Run")}
SIZES.update({"Boundary.EchoChar": [0x1f686], "Boundary.EchoBit": [1], "Boundary.EchoInt": [17]})
CONTROLS = dict(DOTNET_PROCESSOR_COUNT="1", DOTNET_TieredCompilation="0")


def require(ok, label):
    if not ok:
        raise ValueError(label)


def guard():
    h = Path(os.environ["GIVE_LAB_HOLD"])
    require(h.is_absolute() and h.parent.is_dir() and not os.path.lexists(h), "HOLD")


def digest(p):
    return hashlib.sha256(p.read_bytes()).hexdigest()


def encode(item):
    return (json.dumps(item, sort_keys=True, separators=(",", ":")) + "\n").encode()


def save(path, data):
    guard()
    with path.open("xb") as stream:
        stream.write(encode(data))


def sources():
    return {name: digest(HERE / name) for name in ("Ownership.csproj", "Program.cs", "Sampling.cs",
            "Marks.gv", "Direct.gv", "Boundary.gv", "Trap.gv", "prepare.sh", "audit.py", "Protocol.md")}


def inputs(lab):
    w = lab.parent
    require({p: digest(w / p) for p in PATCHES} == PATCHES, "patch identity")
    feed = {p.name: digest(p) for p in (w / "feed").glob("*.nupkg")}
    for side in SIDES:
        require(feed == json.loads((w / side / "Benchmarks/ScoreCapture/packages.json").read_bytes()), "feed")
    archive = HERE.parent / "PortableTransfer/slot26.json.gz"
    require(digest(archive) == "3170792f9a2a97a3f825ec8654471e534610c96a87970f7640a7efe7d6380833", "Slot 26")
    guard()
    sdk = subprocess.check_output(["dotnet", "--version"], text=True).strip()
    guard()
    cpu = subprocess.check_output(["sysctl", "-n", "machdep.cpu.brand_string"], text=True).strip()
    host = dict(cpu=cpu, sdk=sdk, arch=platform.machine(), os=platform.mac_ver()[0])
    previous = json.loads(gzip.decompress(archive.read_bytes()))
    require(all(previous["host"][k] == v for k, v in host.items()), "host")
    return dict(host=host, feed=feed, trees=TREES, patches=PATCHES, controls=CONTROLS, order=ORDER,
                slot26=digest(archive), sources=sources())


def value(route, n):
    if route == "Direct.Run":
        k = n // 2
        a, b = 2 + k*k, 7 + k*(k+1)
        if n % 2:
            a, b = b, 2 + (k+1)**2
        return 1009*a + b
    if route == "Reuse.Run":
        a, b = 0, 100
        for i in range(1, n, 2):
            a, b = a + 1, a + 10
        return a*100 + b
    if route == "Marks.Latest":
        return ord(("🚆𐐷" * (n//2 + 1))[n-1]) if n else 33
    return n


def work(side):
    for route, sizes in SIZES.items():
        for n in sizes:
            for prepared in (True, False):
                count = 1 if n == 512 else 8
                yield dict(route=route, n=n, answer=value(route, n), prepared=prepared, count=count,
                           calls=1+12*count, aliases=side == "base" and route in
                           ("Boundary.EchoBit", "Boundary.EchoChar"))


def validate(data):
    require(data["sources"] == sources() and data["trees"] == TREES and data["patches"] == PATCHES and
            data["controls"] == CONTROLS and data["order"] == ORDER, "provenance")
    require({k: hashlib.sha256(v.encode()).hexdigest() for k, v in data["plans"].items()} == PLANS, "wire")
    a, b = [data["artifacts"][k] for k in SIDES]
    require(a.keys() == b.keys() and {k for k in a if a[k] != b[k]} == {"Monad.MapExecution.dll"}, "caller")
    require(a["Series.gv"] == "25e2b3c61501c4c812d44cb3683a2a685aaaa03c360cd7c64a4f8a0cceb20e49"
            and a["Reuse.gv"] == "d4de3ebdd58d2670a77083ab0c3c569a3ad5f87f97fddf37034a9a2692337fd9", "fixtures")
    points = {k: [0, 1, 2, 17, 512, 17, 0] for k in ("Marks.Latest", "Direct.Run", "Reuse.Run")}
    points.update({"Boundary.EchoChar": [0, 65, 0x1f686, 0x10437, 0x10ffff, 0x1f686],
                   "Boundary.EchoBit": [0, 1, 0, 1], "Boundary.EchoInt": [0, 17, -1, 2147483647, 17]})
    for side in SIDES:
        require(data["exercise"][side] == list(work(side)), "workload")
        checks = data["checks"][side]
        require(len(checks) == 59, "incomplete checks")
        rows = iter(checks)
        for route, ns in points.items():
            identity = route.startswith("Boundary.")
            for n in ns:
                row = next(rows)
                require((row["route"], row["n"], row["expected"]) == (route, n, value(route, n)), route)
                require(row["columns"] == int(side == "candidate" and route == "Marks.Latest") and
                        row["folds"] == int(side == "candidate" and route == "Direct.Run"), "eligibility")
                aliases = (side == "base" and route != "Boundary.EchoInt") if identity else None
                require(row["aliases"] == aliases, "identity")
                used = row["Used"]
                require(used["Iterations"] == (0 if identity else n) and
                        row["visits"] == (n if route == "Marks.Latest" else 0), "visits")
                require(row["OutputUsed"] == (1 if route == "Boundary.EchoBit" else 4), "output")
                caps = [("slot", used["Slots"]), ("iteration", used["Iterations"]),
                        ("data byte", row["DataPeak"]), ("output byte", row["OutputUsed"])]
                require([(f["Resource"], f["Limit"]) for f in row["failures"]] ==
                        [(k, v-1) for k, v in caps if v] and
                        all(f["OutputUsed"] == 0 for f in row["failures"]), "quota")
                require(row["Truncated"] == (n == 512 and route in ("Marks.Latest", "Reuse.Run")), "log cap")
        for n in (0, 1, 2, 17, 512):
            for i in dict.fromkeys([-1, 0, 1, n//2, n-1, n]):
                expected = ord("🚆𐐷"[i % 2]) if 0 <= i < n else 33
                require(next(rows) == dict(route="Marks.Pick", n=n, i=i, expected=expected), "char position")
        require(next(rows) == dict(route="Trap.Run", visit=4, fault="DivideByZeroException") and
                next(rows, None) is None, "fault")
    def common(row):
        return {k: v for k, v in row.items() if k not in ("aliases", "columns", "folds")}
    for x, y in zip(data["checks"]["base"], data["checks"]["candidate"], strict=True):
        require(common(x) == common(y), "work, trace, fault or debit drift")


def launch(lab, side, mode, dest, pin=None):
    env = dict(CONTROLS, PATH="/usr/bin:/bin", LANG="C", TMPDIR=str(lab.parent / "temp") + "/")
    if mode == "allocation":
        require(pin and len(pin) == 64, "approval pin")
        env["GIVE_OWNERSHIP_APPROVED"] = pin
    guard()
    p = subprocess.run([lab / ("bin-" + side) / "Ownership", mode, SIDES[side], dest], cwd=lab,
                       capture_output=True, text=True, env=env)
    require(p.returncode == 0 and not p.stderr, (side, mode, p.returncode, p.stderr[:500]))
    return list(map(json.loads, p.stdout.splitlines()))


def artifacts(lab):
    return {k: {str(p.relative_to(lab / ("bin-" + k))): digest(p)
            for p in (lab / ("bin-" + k)).rglob("*") if p.is_file()} for k in SIDES}


def plans(lab):
    wires = {}
    for route in PLANS:
        a, b = [(lab / k / (route + ".json")).read_bytes() for k in SIDES]
        require(a == b and hashlib.sha256(a).hexdigest() == PLANS[route], route)
        wires[route] = a.decode()
    return wires


def admit(lab):
    initial = inputs(lab)
    binaries = artifacts(lab)
    checks = {}
    for k in SIDES:
        guard()
        (lab / k).mkdir()
        checks[k] = launch(lab, k, "check", lab / k)
    wires = plans(lab)
    plain = {k: launch(lab, k, "exercise", lab / "base") for k in SIDES}
    data = dict(initial, artifacts=binaries, plans=wires, checks=checks, exercise=plain)
    validate(data)
    require(artifacts(lab) == binaries and inputs(lab) == initial, "preflight drift")
    save(lab / "manifest.json", data)
    print("admitted", digest(lab / "manifest.json"))


def verify(lab, pin):
    p = lab / "manifest.json"
    require(digest(p) == pin, "pin")
    data = json.loads(p.read_bytes())
    validate(data)
    require(all(data[k] == v for k, v in inputs(lab).items()) and plans(lab) == data["plans"]
            and artifacts(lab) == data["artifacts"], "manifest drift")
    return data


def summary(data, samples):
    validate(data)
    require(len(samples) == 4, "pairs")
    table = []
    for side, rows in zip(ORDER, samples, strict=True):
        out = []
        for item, expected in zip(rows, work(side), strict=True):
            require(item["work"] == expected and len(item["batches"]) == 12, "sample work")
            require(all(type(v) is int and v > 0 for v in item["batches"] +
                        [item["read"], item["bind"], item["first"]]), "counter")
            values = [v / expected["count"] for v in item["batches"][3:]]
            mid = median(values)
            out.append(dict(**expected, median=mid, low=min(values), high=max(values),
                            noisy=stdev(values) / mean(values) > .1 or max(values)-min(values) > mid*.25,
                            read=item["read"], bind=item["bind"], first=item["first"]))
        table.append(out)
    deltas = [[b["median"] - a["median"], c["median"] - d["median"]]
              for a, b, c, d in zip(*table, strict=True)]
    return dict(rows=table, deltas=deltas)


def main():
    guard()
    verb, root, *args = sys.argv[1:]
    lab = Path(root).resolve()
    if verb == "inputs":
        inputs(lab)
    elif verb == "admit":
        admit(lab)
    elif verb == "verify":
        verify(lab, *args)
        print("verified", *args)
    elif verb == "allocation":
        pin, = args
        require(os.environ.get("GIVE_OWNERSHIP_APPROVED") == pin, "requires separate approval")
        data = verify(lab, pin)
        dest = lab / "allocation"
        guard()
        dest.mkdir()
        samples = []
        for i, side in enumerate(ORDER):
            rows = launch(lab, side, "allocation", lab / "base", pin)
            save(dest / f"arm-{i}.json", rows)
            samples.append(rows)
        verify(lab, pin)
        result = summary(data, samples)
        save(dest / "summary.json", result)
        guard()
        with (dest / "raw.json.gz").open("xb") as stream:
            stream.write(gzip.compress(encode(dict(manifest=data, samples=samples)), mtime=0))
        print(digest(dest / "raw.json.gz"), digest(dest / "summary.json"))
    elif verb == "replay":
        raw_pin, pin = args
        require(digest(lab) == raw_pin, "archive")
        data = json.loads(gzip.decompress(lab.read_bytes()))
        require(hashlib.sha256(encode(data["manifest"])).hexdigest() == pin, "manifest")
        sys.stdout.buffer.write(encode(summary(data["manifest"], data["samples"])))
    else:
        raise ValueError(verb)


if __name__ == "__main__":
    main()
