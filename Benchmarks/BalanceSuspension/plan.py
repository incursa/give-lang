"""Offline Balance proposal only. Validate source and oracle pins without running a service."""
import argparse
from collections import Counter
import gzip
import json
from pathlib import Path
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "ServiceJoinCases"))
import preflight as prior
from preflight import ARMS, digest, encode, require, sha

CASES = ("asset-held", "both-held")
RUNTIMES = ("jit", "aot")
REVISIONS = dict(zip(prior.BUILDS, ("base36", "async03"), strict=True))
ARCHIVE = "573f783bf3a5116c7567e50c6228974f53924d24d8b61e0f24e04d13864022ec"
PATCH = "b3cd40663085a84c4c8ba06df7e544886b163beb12b0733bc6bb91a657d13524"
SOURCE = {
    "base36": "6b003adbb767954847adf2d68cf6e3c2c19de502f49ec63017f72da439ddeec0",
    "async03": "a84faf8625ebf63757f87a12c5a24e75023b31c8da848be3b99588274003974c",
}


def project():
    blocks = []
    for block in range(1, 13):
        rows = [(case, rt, REVISIONS[revision], arm)
                for b, case, rt, revision, arm in prior.schedule() if b == block and case in CASES]
        require(len(set(rows)) == len(rows) == 24, "incomplete block")
        if block % 2 == 0:
            require(rows == blocks[-1][::-1], "order")
        blocks.append(rows)
    for case in CASES:
        for rt in RUNTIMES:
            cells = [[(v, a) for c, r, v, a in block if (c, r) == (case, rt)] for block in blocks]
            for position in zip(*cells, strict=True):
                require(Counter(position) == {(v, a): 2 for v in REVISIONS.values() for a in ARMS},
                        "position imbalance")
    return [(b, *row) for b, block in enumerate(blocks, 1) for row in block]


def verify_sources(trial, patch):
    path = Path("Experiments/Runtime/AsyncIndependent.cs")
    require(digest(prior.ROOT / path) == SOURCE["base36"], "baseline runtime")
    if trial is not None or patch is not None:
        require(trial is not None and patch is not None, "pass both trial and patch")
        require(digest(patch) == PATCH and digest(trial / path) == SOURCE["async03"], "trial runtime")
        def unchanged(root):
            return {p.name: digest(p) for p in (root / path.parent).glob("*.cs") if p.name != path.name}
        require(unchanged(prior.ROOT) == unchanged(trial), "other runtime source drift")


def prepare():
    path = HERE.parent / "ServiceJoinRun/slot25.json.gz"
    require(digest(path) == ARCHIVE, "prior archive")
    manifest = json.loads(gzip.decompress(path.read_bytes()))["manifest"]
    require(sha(encode(list(prior.schedule()))) == manifest["schedule"], "prior order")
    for name, pin in manifest["sources"].items():
        require(digest(prior.ROOT / name) == pin, "caller drift " + name)
    inputs = manifest["admission"]["files"]["input"]
    require(sha(prior.IDS) == inputs["ids.bin"], "IDs")
    checks = manifest["admission"]["checks"]
    controls = checks["stage27/jit"]["controls"][1:]
    require(len(controls) == 120, "control count")
    oracle = {}
    for case in prior.CASES:
        _, work, events, counts, ids = prior.expected(case)
        oracle[case] = dict(work=work, events=sha(events.encode()), counts=counts)
        for group in checks.values():
            require(group["controls"][1:] == controls, "cancellation or context control")
            for arm in ARMS:
                row = group["cases"][case + "/" + arm]
                require((row["work"], row["trace"], row["counts"], row["plain"][1:]) ==
                        (work, oracle[case]["events"], counts, [work, ids]), "oracle drift")
    schedule = project()
    return dict(schema="give.balance.suspension.proposal.v1", prior=ARCHIVE,
                tree="5833ae9cc62e9903bd6006103e205e43814b5ea4", patch=PATCH, runtimeSources=SOURCE,
                protocol=digest(HERE / "Protocol.md"), controls=sha(encode(controls)),
                oracle=oracle, ids=inputs["ids.bin"], schedule=schedule, order=sha(encode(schedule)))


if __name__ == "__main__":
    prior.guard()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--trial", type=Path)
    parser.add_argument("--patch", type=Path)
    args = parser.parse_args()
    verify_sources(args.trial, args.patch)
    sys.stdout.buffer.write(encode(prepare()))
