"""Offline Slot 33 proposal and file checks. No build, launch, timer or reservation."""
import argparse
from collections import Counter
import json
from pathlib import Path
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "BalanceSuspension"))
import replay30 as old
from replay30 import a, digest, encode, guard, plan, require, sha

TREE = "bdc5238edbb04eccfed1a565cd9f98068842aa8f"
TAR = "5b6eabfb8b872aa2c684468b9753ae080bf4c6059d88d9222fc5f070f7eff96c"
PATCH = "d5cd6f6ad3833b39367b4c9ef23df6230b518b2e2fd4e25d51e1c28e1e50e3e4"
SIDES = {"base36": "base38b", "async03": "balance39c"}
SOURCE = {"base38b": plan.SOURCE["async03"],
          "balance39c": "439f896f94c97eac7ea0a2c87fb21dd940c179ddb9c03d5cc6de2e6e3304b671"}
ORDER = "161487da593903a05003b73ada05d814bccf020e4b71f55fa0f8ebea0ac874fd"
API = "5a491c6e32c970a8a358d60bf9ee275376e271003509cd24184f5ade24215e27"
GRAPH = "b7bd5882dd14ef85e35eada2d9b9617978307a3feaeaced67e8282a5b2b8d5b2"
PROVIDERS = [dict(name=k, input="int", output="int", effect="read") for k in ("Asset", "Offset")]


def project(rows):
    require(sha(encode(rows)) == a.ORDER, "Slot 30 schedule")
    projected = [(b, mode, engine, SIDES[side], arm) for b, mode, engine, side, arm in rows]
    require(len(projected) == len(set(projected)) == 288 and sha(encode(projected)) == ORDER, "order")
    for n in range(0, 288, 48):
        require([r[1:] for r in projected[n:n+24]][::-1] ==
                [r[1:] for r in projected[n+24:n+48]], "not reversed")
    for mode in plan.CASES:
        for engine in plan.RUNTIMES:
            positions = [[(v, arm) for b, c, rt, v, arm in projected
                          if (b, c, rt) == (block, mode, engine)] for block in range(1, 13)]
            for column in zip(*positions, strict=True):
                require(Counter(column) == {(v, arm): 2 for v in SOURCE for arm in plan.ARMS}, "imbalance")
    return projected


def sources(base, candidate, patch):
    require(digest(patch) == PATCH, "patch")
    name = Path("Experiments/Runtime/AsyncIndependent.cs")
    for root, side in ((base, "base38b"), (candidate, "balance39c")):
        require(digest(root/name) == SOURCE[side], side)
    def rest(root):
        return {p.name: digest(p) for p in (root/name.parent).iterdir() if p.is_file() and p.name != name.name}
    require(rest(base) == rest(candidate), "runtime drift")
    for k, pin in a.previous()["sources"].items():
        require(digest(base/k) == digest(candidate/k) == pin, k)
    for root in (base, candidate):
        project_file = root/"Benchmarks/MatchedMore/Flows.msproj.json"
        require(json.loads(project_file.read_bytes())["clrImports"][3:] == PROVIDERS, "provider order")


def balance(items):
    entry, = [r for r in items if r["name"] == "Balance"]
    return entry


def check_graph(info, api):
    require(info["planSha256"] == GRAPH, "plan pin")
    graph = balance(info["document"]["exports"])["plan"]
    ops = [step["activity"] for step in graph["steps"]]
    expected = [(1, "Parameter", [], "pure"), (2, "host.Asset", [1], "read"),
                (3, "host.Offset", [1], "read"), (4, "Add", [2, 3], "pure")]
    require([(x["id"], x["name"], x["inputs"], x["effect"]) for x in ops] == expected
            and all(x["type"] == "int" and not x["guards"] and not x["after"] for x in ops)
            and graph["roots"] == [4] and graph["result"] == 4, "Balance plan")
    cil = balance(info["exports"])["cil"]
    counts = cil["async"]
    require((cil["strategy"], cil["reason"], counts["callbackSites"], counts["joinSites"],
             counts["sharedInputs"]) == ("async-independent", "independent-int-pair", 2, 1, 1), "route")
    entry = balance(api["exports"])
    calls = [(x["id"], x["resource"], x["inputs"]) for x in entry["graph"]["nodes"] if x["op"] == "ClrCall"]
    require(entry["isAsync"] and entry["clrImports"] == PROVIDERS and
            calls == [(2, "Asset", [1]), (3, "Offset", [1])], "provider identity")


def inspect(root):
    """Use on a previously authorized build directory only. Never load the DLLs."""
    path = root/"flows"
    runtime = digest(path/"Monad.Runtime.dll")
    require(digest(root/"build/bin/Library/release/Monad.Runtime.dll") == runtime, "runtime copy")
    require(digest(path/"MatchedFlows.dll") == a.prior.FLOW, "service byte drift")
    require(digest(root/"flows.json") == a.INSPECTION, "inspection drift")
    api = json.loads((path/"api.json").read_bytes())
    check_graph(json.loads((root/"flows.json").read_bytes()), api)
    require(api.pop("runtimeSha256").lower() == runtime and api["assemblySha256"].lower() == a.prior.FLOW
            and sha(encode(api)) == API, "API binding")
    return dict(runtime=runtime, assembly=a.prior.FLOW, inspection=a.INSPECTION,
                api=digest(path/"api.json"), compiler=digest(root/"build/bin/Library/release/Monad.Library.dll"))


def proposal():
    prior = old.read()["manifest"]
    old.slot.validate(prior, old.PIN)
    original = plan.prepare()
    return dict(schema="give.balance.operands.plan.v1", tree=TREE, tar=TAR, patch=PATCH,
                sources=SOURCE, parent=old.PIN, parentArchive=old.ARCHIVE, parentOrder=a.ORDER,
                order=ORDER, schedule=project(prior["order"]), controls=original["controls"],
                fixed={k: prior["files"]["inputs"][k] for k in a.FIXED},
                work=original["oracle"], host=prior["host"], env=prior["controls"], feed=prior["feed"],
                caller=a.CALLER, providers=PROVIDERS, plan=GRAPH, inspection=a.INSPECTION,
                service=a.prior.FLOW, normalizedApi=API, protocol=digest(HERE/"Protocol.md"))


if __name__ == "__main__":
    guard()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--sources", nargs=3, type=Path, metavar=("BASE", "CANDIDATE", "PATCH"))
    parser.add_argument("--outputs", nargs=2, type=Path, metavar=("BASE_OUT", "CANDIDATE_OUT"))
    args = parser.parse_args()
    if args.sources:
        sources(*args.sources)
    record = proposal()
    if args.outputs:
        guard()
        pair = {v: inspect(p) for v, p in zip(SOURCE, args.outputs, strict=True)}
        require(len({d["runtime"] for d in pair.values()}) == 2, "same runtime twice")
        record["observedFiles"] = pair
    sys.stdout.buffer.write(encode(record))
