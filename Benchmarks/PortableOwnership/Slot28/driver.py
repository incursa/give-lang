"""Slot 28. Reuse the pinned Slot 27 caller and comparator without changing either."""
import gzip
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
import audit as old

require, digest, guard = old.require, old.digest, old.guard
RUNTIME = "Monad.MapExecution.dll"
PREVIOUS = "36038883861eddf7dca482a4f9a5809feb0201e67ee42323aed33bd70c2ece21"
PRIOR_PIN = "bf5f1380db55239271fd5681be77c4c16021c5816a0a590acfda5260c3585d98"
PATCHES = dict(old.PATCHES, **{
    "runtime31AB.patch": "1908be26cfcc20e1c1feed91d42df72953f65003020295cf3a1649d65d6cb7ee",
    "runtime31B.patch": "bc53749b8708000645c999cb8c36c43a4947fef95c6469af45c91a2933055f10",
})
TREES = [old.TREES[0], "efac02edeecb14ba5f70aed7929a666268c1919d"]
CHANGED = {
    "base": "87626a5d21e4f240425af17f65c44568bac1916e1c15f002c61676484d1d4a8b",
    "candidate": "96aab24158e2bdc5a1aa813ae4d1adf139f144324621b86f0ff4c073bfe1aa5e",
}


def pin(data):
    return hashlib.sha256(old.encode(data)).hexdigest()


def reference():
    archive = old.HERE / "slot27.json.gz"
    require(digest(archive) == PREVIOUS, "Slot 27 archive")
    raw = json.loads(gzip.decompress(archive.read_bytes()))
    m = raw["manifest"]
    require(pin(m) == PRIOR_PIN, "Slot 27 manifest")
    require(old.encode(old.summary(m, raw["samples"])) ==
            (old.HERE / "slot27-summary.json").read_bytes(), "Slot 27 replay")
    return m


def metadata():
    return dict(schema="give.ownership.slot28.v1", trees=TREES, patches=PATCHES,
                changed=CHANGED, roles={"base": "stage35b", "candidate": "runtime31AB"},
                assertionSelectors=old.SIDES, slot27=PREVIOUS, priorManifest=PRIOR_PIN,
                driver={k: digest(HERE / k) for k in ("driver.py", "Protocol.md")})


def inputs(lab):
    prev = reference()
    w = lab.parent
    require({k: digest(w / k) for k in PATCHES} == PATCHES, "source inputs")
    paths = [line.split(" b/")[1] for line in (w / "runtime31AB.patch").read_text().splitlines()
             if line.startswith("diff --git ")]
    for side in old.SIDES:
        require(pin({p: digest(w / side / p) for p in paths}) == CHANGED[side], "runtime source")
    current = old.inputs(lab)
    for key in ("patches", "trees"):
        current.pop(key)
    require(all(prev[k] == v for k, v in current.items()), "host, feed or caller drift")
    return dict(current, **metadata())


def deployment(artifacts, prev):
    before = prev["artifacts"]
    require(artifacts["base"] == before["base"], "baseline deployment")
    after = artifacts["candidate"]
    require(after[RUNTIME] not in [arm[RUNTIME] for arm in before.values()], "old assembly")
    require(after == dict(before["candidate"], **{RUNTIME: after[RUNTIME]}), "caller drift")


def validate(data):
    prev = reference()
    deployment(data["artifacts"], prev)
    expected = dict(prev, **metadata())
    expected["artifacts"] = data["artifacts"]
    require(old.encode(data) == old.encode(expected), "input, work or parity drift")
    return prev


def prepare(lab):
    reference()  # Includes the exact hash of the original build script.
    script = old.HERE / "prepare.sh"
    text = script.read_text()
    entry = '"$H/audit.py"'
    require(text.count(entry) == 2, "build entry points")
    guard()
    subprocess.run(["/bin/sh", "-c", text.replace(entry, '"$H/Slot28/driver.py"'),
                    script, lab.parent, lab.name], check=True)


def admit(lab):
    initial = inputs(lab)
    binaries = old.artifacts(lab)
    deployment(binaries, reference())
    checks = {}
    for side in old.SIDES:
        guard()
        (lab / side).mkdir()
        checks[side] = old.launch(lab, side, "check", lab / side)
    plans = old.plans(lab)
    exercise = {k: old.launch(lab, k, "exercise", lab / "base") for k in old.SIDES}
    data = dict(initial, artifacts=binaries, plans=plans, checks=checks, exercise=exercise)
    validate(data)
    require(old.artifacts(lab) == binaries and old.plans(lab) == plans and
            inputs(lab) == initial, "preflight drift")
    old.save(lab / "manifest.json", data)
    print("Slot 28 admitted", pin(data))


def verify(lab, approved):
    path = lab / "manifest.json"
    require(digest(path) == approved, "manifest pin")
    data = json.loads(path.read_bytes())
    validate(data)
    require(all(data[k] == v for k, v in inputs(lab).items()) and old.plans(lab) == data["plans"]
            and old.artifacts(lab) == data["artifacts"], "manifest drift")
    return data


def summary(data, samples):
    # validate proves the work contract identical. Pass the pinned reference
    # contract and only this campaign's samples to the shared statistics.
    contract = validate(data)
    result = old.summary(contract, samples)
    cells = []
    for a, b, c, d in zip(*result["rows"], strict=True):
        pairs = []
        for base, candidate in ((a, b), (d, c)):
            lo, hi = base["median"], candidate["median"]
            pairs.append(dict(delta={k: candidate[k] - base[k] for k in ("read", "bind", "first", "median")},
                              percent=100 * (hi - lo) / lo, over=10 * hi > 11 * lo,
                              noisy=base["noisy"] or candidate["noisy"]))
        verdict = ("over" if any(p["over"] for p in pairs) else
                   "inconclusive" if any(p["noisy"] for p in pairs) else "within")
        cells.append(dict(route=a["route"], prepared=a["prepared"], n=a["n"],
                          AB=pairs[0], BA=pairs[1], verdict=verdict))
    return dict(result, cells=cells, manifest=pin(data), roles=data["roles"], order=data["order"])


def allocation(lab, approved):
    require(os.environ.get("GIVE_SLOT28_APPROVED") == approved, "separate approval required")
    data = verify(lab, approved)
    out = lab / "allocation"
    guard()
    out.mkdir()
    samples = []
    for i, side in enumerate(old.ORDER):
        rows = old.launch(lab, side, "allocation", lab / "base", approved)
        old.save(out / f"arm-{i}.json", rows)
        samples.append(rows)
    verify(lab, approved)
    archive = out / "raw.json.gz"
    guard()
    with archive.open("xb") as stream:
        stream.write(gzip.compress(old.encode(dict(manifest=data, samples=samples)), mtime=0))
    old.save(out / "summary.json", summary(data, samples))
    print(digest(archive), digest(out / "summary.json"))


def main():
    guard()
    verb, root, *args = sys.argv[1:]
    lab = Path(root).resolve()
    if verb == "replay":
        raw_pin, approved = args
        require(digest(lab) == raw_pin, "archive")
        raw = json.loads(gzip.decompress(lab.read_bytes()))
        require(pin(raw["manifest"]) == approved, "manifest")
        sys.stdout.buffer.write(old.encode(summary(raw["manifest"], raw["samples"])))
    elif verb == "verify":
        verify(lab, *args)
        print("Slot 28 verified", *args)
    else:
        {"prepare": prepare, "inputs": inputs, "admit": admit, "allocation": allocation}[verb](lab, *args)


if __name__ == "__main__":
    main()
