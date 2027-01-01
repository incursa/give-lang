"""Verify a paired numeric compiler experiment without running any compiled code."""
from collections import defaultdict
from functools import lru_cache
from hashlib import sha256
import json
from pathlib import Path
import random
from statistics import median
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "Matched"))
import report as original
from campaign import CASES, CONTROLS, FAMILIES, REVISION, command, need, sha
from fixtures import csv
from challenge import probes

PROTOCOL = "7aa7546d14d95d4b28a15944f5e20740e8fecf526852caa0f0f5084c00fb3187"
REFS = {"jit": ("cs-jit",), "aot": ("cs-aot", "native"), "wasm": ("c-wasm",)}
ROLES = ("old", "new")


def digest(data):
    return sha256(original.encode(data)).hexdigest()


@lru_cache
def baseline():
    original.archive_summary()
    return json.loads(original.gzip.decompress(original.ARCHIVED_BUNDLE.read_bytes()))["pins"]


def order(block):
    groups = [(f, case, arm) for f in FAMILIES for case in CASES for arm in REFS]
    rng = random.Random((1409, 5921)[block // 2])
    rng.shuffle(groups)
    launches = []
    for f, case, arm in groups:
        pair = list(ROLES)
        refs = list(REFS[arm])
        rng.shuffle(pair)
        rng.shuffle(refs)
        labels = pair + refs if rng.randrange(2) else refs + pair
        launches.extend((f, case, arm, label) for label in labels)
    return list(reversed(launches)) if block % 2 else launches


def invocation(family, case, pair, label, preflight):
    arm = pair if label in ROLES else label
    args = command(family, case, arm, preflight)
    # Store portable paths in the evidence, including which binary was invoked.
    paths = [Path(x).relative_to(original.ROOT).as_posix() if Path(x).is_absolute() else x for x in args]
    if label in ROLES and (label == "new" or arm == "aot"):
        base = "@candidate" if label == "new" else "tmp/matched-delta/old"
        i = 2 if arm == "wasm" else 0
        paths[i] = paths[i].replace("tmp/matched/", base+"/")
    if case == "challenge":
        paths[-3] = f"tmp/matched-delta/old/{family}/challenge.csv"
    return paths


def lines(row, pins, preflight=False):
    f, case, pair, label = (row[k] for k in ("family","case","pair","label"))
    need(row["argv"] == invocation(f, case, pair, label, preflight), "different executable or options")
    arm = pair if label in ROLES else label
    need(row["arm"] == arm, "unexpected deployment")
    # Adapt to the sealed validator only after checking the actual arguments.
    # The adversarial fixture is used only in preflight, which reports no times.
    name = "valid" if case == "challenge" else case
    expected = [Path(x).relative_to(original.ROOT).as_posix() if Path(x).is_absolute() else x
                for x in command(f, name, arm, preflight)]
    return original.verified_launch(dict(row, case=name, argv=expected), f, name, arm, pins, preflight)


def verify_pins(pins):
    old = baseline()
    need(pins["protocol"] == PROTOCOL == sha(HERE / "Protocol.md"), "protocol drift")
    need(pins["base"] == REVISION and pins["controls"] == CONTROLS, "different source or policy")
    need(pins["environment"] == {k: v for k, v in old.items() if k != "files"}, "host changed")
    need(len(pins["candidate"]) == 40 and pins["candidate"] != REVISION, "invalid candidate")
    need(set(pins["domains"]) == set(FAMILIES), "family matrix")
    for f, d in pins["domains"].items():
        for name in ("plan.json", "kernel/GiveNumeric.dll", "kernel/GiveNumeric.wasm",
                     "jit/Measure.dll", "jit/libclrjit.dylib", "jit/libcoreclr.dylib", "jit/Measure",
                     "native", "control.wasm", "cs-aot/Measure", "cs-jit/GiveNumeric.dll"):
            need(d["old"][name] == old["files"]["tmp/matched/"+f+"/"+name], "baseline drift "+name)
        for name in ("plan.json", "jit/Measure.dll", "jit/libclrjit.dylib", "jit/libcoreclr.dylib",
                     "jit/Measure", "aot-host", "api"):
            need(d["new"][name] == d["old"][name], "changed input "+name)
        for k in ROLES:
            a = d[k]
            need(a["kernel/GiveNumeric.dll"] == a["jit/GiveNumeric.dll"] == a["aot-input"],
                 "kernel input changed")
            need(a["aot/Measure"] and a["kernel/GiveNumeric.wasm"], "missing deployment")
    need(pins["challenges"] == {f: sha256(csv(probes(f))).hexdigest() for f in FAMILIES}, "probe drift")


def summarize(raw):
    need(raw["schema"] == "give.numeric.paired.v1", "unknown measurement")
    pins = raw["pins"]
    verify_pins(pins)
    expected = [(f, case, arm, role) for f in FAMILIES for case in (*CASES, "challenge")
                for arm in REFS for role in ROLES]
    for key, row in zip(expected, raw["preflight"], strict=True):
        need(tuple(row[k] for k in ("family","case","pair","label")) == key, "preflight order")
        # Untimed execution verifies each status and result in the pinned host.
        lines(row, pins["environment"], True)
    observed = defaultdict(dict)
    need(len(raw["blocks"]) == 4, "incomplete blocks")
    for block, records in enumerate(raw["blocks"]):
        for (f, case, arm, label), row in zip(order(block), records, strict=True):
            need((row["family"], row["case"], row["pair"], row["label"]) ==
                 (f, case, arm, label), "unbalanced or misidentified launch")
            samples = lines(row, pins["environment"])
            observed[f, case, arm, label][block] = original.stats(samples)

    results = []
    for f in FAMILIES:
        for target, (arm, ref, limit) in original.TARGETS.items():
            cases = []
            for case in CASES:
                cells = {k: [observed[f, case, arm, k][i] for i in range(4)] for k in (*ROLES, ref)}

                def ratios(a, b):
                    return [median(cells[a][i]["median"] / cells[b][i]["median"] for i in (j, j+1))
                            for j in (0, 2)]

                pairs = dict(old=ratios("old", ref), new=ratios("new", ref), change=ratios("new", "old"))
                noisy = any(x["variable"] for series in cells.values() for x in series)
                noisy |= any(abs(y/x - 1) > .10 for x, y in pairs.values())
                cases.append(dict(case=case, ns={k: median(x["median"] for x in series)
                                              for k, series in cells.items()}, variable=noisy, **pairs))
            family = {k: [median(c[k][i] for c in cases) for i in range(2)] for k in pairs}
            results.append(dict(family=f, target=target, limit=limit, cases=cases, **family))
    return dict(candidate=pins["candidate"], base=REVISION, results=results, evidence=digest(raw))
