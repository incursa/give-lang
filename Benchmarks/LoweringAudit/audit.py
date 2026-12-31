"""Inventory scalar CIL decisions on actual projects, without running their code."""
import argparse
from collections import Counter
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import sys


def check_model(plan, cil):
    """Independently follow all completion roots, then count the result expression."""
    nodes = {s["activity"]["id"]: s for s in plan["steps"]}
    if set(nodes) != set(range(1, len(plan["steps"]) + 1)) or cil["slots"] != len(nodes):
        raise ValueError("Slot count or identity mismatch")
    seen = set()
    pending = plan["roots"].copy()
    while pending:
        i = pending.pop()
        if i in seen:
            continue
        seen.add(i)
        step = nodes[i]
        activity = step["activity"]
        pending.extend(activity["inputs"])
        pending.extend(map(abs, activity["guards"]))
        pending.extend(activity["after"])
        pending.extend(step.get("predecessors", []))
        if step["previous"] is not None:
            pending.append(step["previous"])
    if sorted(nodes.keys() - seen) != cil["unreachable"]:
        raise ValueError("Reachable slots disagree with inspection")
    costs = {}
    for i in sorted(nodes):
        costs[i] = 1 + sum(costs[j] for j in nodes[i]["activity"]["inputs"])
    if str(costs[plan["result"]]) != cil["expandedOccurrences"]:
        raise ValueError("Expanded result size disagrees with inspection")


def inspect(root, compiler, path, expected):
    proc = subprocess.run(["dotnet", compiler, "inspect", path], cwd=root,
                          stdout=subprocess.PIPE, check=True)
    doc = json.loads(proc.stdout)
    plans = {x["name"]: x["plan"] for x in doc["document"]["exports"]}
    exports = doc["exports"]
    if (sorted(plans) != sorted(expected) or len(plans) != len(doc["document"]["exports"])
            or sorted(x["name"] for x in exports) != sorted(expected)):
        raise ValueError(f"{path} changed the export set")
    for x in exports:
        name = x["name"]
        try:
            check_model(plans[name], x["cil"])
        except (KeyError, ValueError) as exc:
            raise ValueError(f"{path} {name} failed inspection: {exc}") from exc
        yield dict(project=path, name=name, planSha256=doc["planSha256"],
                   scheduling=x["cpu"]["strategy"], cil=x["cil"])


def inventory(root, compiler):
    manifests = {}
    for folder in ("Benchmarks", "Experiments"):
        for f in sorted((root / folder).rglob("*.msproj.json")):
            rel = f.relative_to(root)
            if not {"bin", "obj", "tmp"}.intersection(rel.parts):
                manifests[rel.as_posix()] = json.loads(f.read_bytes())
    roots = {k: v for k, v in manifests.items() if v["exports"]}
    imported = {(root / k).parent.joinpath(name).resolve() for k, v in manifests.items()
                for name in v.get("imports", [])}
    libraries = sorted(manifests.keys() - roots.keys())
    if not roots or any((root / path).resolve() not in imported for path in libraries):
        raise ValueError("No root manifests or an orphaned empty project")
    exports = [e for k, v in roots.items() for e in inspect(root, compiler, k, v["exports"])]
    reasons = Counter(x["cil"]["reason"] for x in exports)
    return dict(schema="give.lowering-audit.v1", compilerSha256=sha256(compiler.read_bytes()).hexdigest(),
                roots=len(roots), importsOnly=libraries, reasons=reasons, exports=exports)


def changes(before, after):
    def index(doc):
        rows = {(e["project"], e["name"]): e for e in doc["exports"]}
        if doc["schema"] != "give.lowering-audit.v1" or len(rows) != len(doc["exports"]):
            raise ValueError("Different schema or duplicate export")
        return rows

    old, new = index(before), index(after)
    result = []
    for key in sorted(old.keys() | new.keys()):
        a, b = old.get(key), new.get(key)
        if a != b:
            result.append(dict(project=key[0], name=key[1], before=a, after=b,
                               sameProjectPlan=bool(a and b and a["planSha256"] == b["planSha256"])))
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("compiler", type=Path, help="Path to Monad.Library.dll")
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--compare", type=Path, help="Earlier inventory JSON")
    args = parser.parse_args()
    report = inventory(args.root.resolve(), args.compiler.resolve(strict=True))
    if args.compare:
        prior = json.loads(args.compare.read_bytes())
        report["previousCompilerSha256"] = prior["compilerSha256"]
        report["changes"] = changes(prior, report)
        print(len(report["changes"]), "changed exports", file=sys.stderr)
    print(report["roots"], "projects,", len(report["exports"]), "exports", file=sys.stderr)
    print(json.dumps(report, sort_keys=True, indent=2))


if __name__ == "__main__":
    main()
