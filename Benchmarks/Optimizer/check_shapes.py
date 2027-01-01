"""Cross-check analysis against unit-cost longest paths of Task Bench's checked plans."""
import argparse
import collections
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile


def require(condition, message):
    if not condition:
        raise ValueError(message)


def check(dll, filename, reference, profile):
    data = filename.read_bytes()
    require(hashlib.sha256(data).hexdigest() == reference["planSha256"], f"{filename}: wrong input")
    export, = json.loads(data)["exports"]
    plan = export["plan"]
    result = subprocess.check_output(["dotnet", dll, "analyze", filename, profile])
    analysis, = json.loads(result)["exports"]
    require(analysis["name"] == export["name"] and analysis["report"]["complete"], "export mismatch")
    trace, = analysis["report"]["alternatives"]
    steps = plan["steps"]
    require(len(steps) == reference["tasks"] + 1 and plan["roots"] == [len(steps)], "unexpected roots")
    levels = {}
    edges = 0
    for step in steps[:-1]:
        a = step["activity"]
        require(a["form"] == "apply" and a["effect"] == "pure" and not (a["guards"] or a["after"]),
                "only ungated Task Bench kernels supported")
        levels[a["id"]] = 1 + max((levels[x] for x in a["inputs"]), default=0)
        edges += len(a["inputs"])
    require(edges == reference["edges"], "edge count mismatch")
    depth = max(levels.values())
    require(trace["workNs"] == len(levels) * 5000 and trace["spanNs"] == depth * 5000,
            "work or critical path duration mismatch")
    path = trace["criticalPath"]
    require(len(path) == depth + 1 and path[-1] == plan["result"], "bad critical path")
    for source, target in zip(path, path[1:]):
        a = steps[target - 1]["activity"]
        require(source in a["inputs"] + a["after"], "disconnected critical path")
    for decision in trace["decisions"][:-1]:
        require(decision["finishNs"] == levels[decision["id"]] * 5000, "unexpected completion")
    forks = sum(d["action"] == "fork" for d in trace["decisions"])
    require(forks == sum(width > 1 for width in collections.Counter(levels.values()).values()),
            "two-worker frontier mismatch")
    return dict(planSha256=reference["planSha256"], tasks=len(levels), edges=edges, depth=depth,
                forkHints=forks, workNs=trace["workNs"], spanNs=trace["spanNs"], criticalPath=path)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("dll", type=Path)
    parser.add_argument("taskbench", type=Path, help="directory containing checks.json and plans/")
    args = parser.parse_args()
    reference = json.loads((args.taskbench / "checks.json").read_bytes())
    require(reference["graphs"], "missing reference graphs")
    costs = dict(workers=2, forkNs=2500, defaultApplyNs=5000)
    with tempfile.TemporaryDirectory(dir=args.taskbench.parent) as scratch:
        profile = Path(scratch) / "profile.json"
        profile.write_text(json.dumps(costs))
        shapes = {name: check(args.dll, args.taskbench / "plans" / (name + ".json"), info, profile)
                  for name, info in reference["graphs"].items()}
    print(json.dumps(dict(upstream=reference["upstream"], commit=reference["commit"],
                          hypotheticalProfile=costs, graphs=shapes), indent=2))


if __name__ == "__main__":
    main()
