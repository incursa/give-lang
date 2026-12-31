"""Offline integration and out-of-sample scoring. Run after the Release build."""
import json
from pathlib import Path
from statistics import median
import subprocess
import sys
import tempfile

FIX = Path(__file__).resolve().parent / "fixtures"
PLAN = FIX / "encode.json"


def require(ok, message):
    if not ok:
        raise ValueError(message)


def run(*args, reject=False):
    result = subprocess.run(["dotnet", sys.argv[1], *map(str, args)], capture_output=True, text=True, timeout=15)
    if reject:
        require(result.returncode == 1 and not result.stdout and result.stderr, f"Expected rejection: {args}")
        return
    require(result.returncode == 0, result.stderr)
    return result.stdout.strip()


def advise(profile, limit, price, plan=PLAN):
    answer = json.loads(run("advise", plan, "Encode", profile, limit, price))
    require(answer["schema"] == "monad.policy.v1" and 1 <= answer["recommendedWorkers"] <= limit,
            "Wrong schema or worker limit")
    return answer


def controls(temp):
    def write(path, value):
        path.write_text(json.dumps(value))
        return path

    profile = FIX / "unique.json"
    original = json.loads(PLAN.read_bytes())
    envelope = write(temp / "inspect.json", dict(schema="monad.inspect.v1", document=original,
                                                sources=[], exports=[dict(name="Encode", stream=None)]))
    raw = advise(profile, 8, 0)
    require(advise(profile, 8, 0, envelope) == raw, "Inspection wrapper changed advice")
    require(advise(profile, 3, 0)["recommendedWorkers"] == 2, "Interpolated an unmeasured width")
    require(advise(profile, 1, 0)["recommendedWorkers"] == 1, "Ignored explicit single worker")
    require(raw["largestStage"] == 7 and raw["constraints"][6]["guards"] == [6], "Lost transform")
    require([s["id"] for s in raw["constraints"] if s["dispatch"] == "ordered"] == [3, 9],
            "Lost resource order")
    for limit, price in [(0, 0), (257, 0), (8, -1), (8, "NaN")]:
        run("advise", PLAN, "Encode", profile, limit, price, reject=True)
    bad = temp / "bad.json"
    for edit in [{"peak": 2}, {"stageNs": {}}, {"cpuNs": -1}, {"elapsedNs": 1}]:
        data = json.loads(profile.read_bytes())
        data["samples"][0].update(edit)
        run("advise", PLAN, "Encode", write(bad, data), 8, 0, reject=True)
    # Artificial scores for an exact tie-band boundary at a non-power-of-two width.
    data = json.loads(profile.read_bytes())
    measurements = [(1, 105), (1, 105), (1, 105), (3, 95), (3, 100), (3, 105)]
    data["samples"] = [dict(workers=w, peak=w, elapsedNs=n, cpuNs=n,
                            stageNs={2: 1, 3: 2, 7: 10, 9: 1}) for w, n in measurements]
    tied = advise(write(bad, data), 3, 0)
    require(tied["recommendedWorkers"] == 1 and tied["reason"] == "fewer-workers-within-mad", "Tie band")
    data["samples"] = data["samples"][3:]
    require(advise(write(bad, data), 3, 0)["recommendedWorkers"] == 3, "Rejected valid width")
    run("advise", PLAN, "Encode", bad, 2, 0, reject=True)
    data["samples"].pop()
    run("advise", PLAN, "Encode", write(bad, data), 3, 0, reject=True)
    original["exports"][0]["plan"]["steps"][1]["activity"]["name"] = "host.Other"
    run("advise", write(bad, original), "Encode", profile, 8, 0, reject=True)

    # A grouped invocation cannot be silently treated as a stream.
    def step(i):
        a = dict(id=i, form="apply", type="int", name="host.Move", inputs=[], guards=[], after=[],
                 effect="ordered", resource="cursor", groups=["left"], literal=None)
        return dict(activity=a, previous=None, predecessors=[] if i == 1 else [1])

    body = dict(steps=[step(1), step(2)], roots=[2], result=2)
    doc = dict(schema="monad.computation.v2", exports=[dict(name="Encode", plan=body)])
    grouped = write(temp / "grouped.json", doc)
    digest = run("fingerprint", grouped, "Encode")
    samples = [dict(workers=1, peak=1, elapsedNs=n, cpuNs=n, stageNs={1: 40, 2: 45}) for n in (90, 91, 92)]
    data = dict(schema="monad.profile.v1", planSha256=digest, scope="invocation",
                workload="synthetic", samples=samples)
    require(advise(write(bad, data), 1, 0, grouped)["constraints"][1]["orderedAfter"] == [1],
            "Missing grouped predecessor")
    data["scope"] = "stream"
    run("advise", grouped, "Encode", write(bad, data), 1, 0, reject=True)
    body["steps"][1]["predecessors"] = []
    run("fingerprint", write(grouped, doc), "Encode", reject=True)


def main():
    scratch = FIX.parents[2] / "tmp"
    scratch.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=scratch) as directory:
        controls(Path(directory))
    # Finish all recommendations before loading the reserved rows.
    answers = {(name, price): advise(FIX / (name + ".json"), 8, price)
               for name in ("unique", "zeros", "aligned", "simdev") for price in (0, 1)}
    require(len({a["planSha256"] for a in answers.values()}) == 1, "Expected a fixed plan")
    require(answers["unique", 0]["recommendedWorkers"] == 8 and
            answers["unique", 1]["recommendedWorkers"] == 4 and
            answers["zeros", 0]["recommendedWorkers"] == 1, "Policy regression")
    held = json.loads((FIX / "holdout.json").read_bytes())
    results = []
    for (name, price), answer in answers.items():
        pick = answer["recommendedWorkers"]
        scores = {}
        for c in answer["candidates"]:
            width = c["workers"]
            rows = [r for r in held[name] if r["workers"] == width]
            require(len(rows) == 3 and c["count"] == 4, "Expected a 4/3 split")
            scores[width] = median(r["elapsedNs"] + price * r["cpuNs"] for r in rows)
        best = min(scores, key=scores.get)
        results.append(dict(workload=name, cpuPrice=price, chosen=pick, bestHeldOut=best, scoresNs=scores,
                            regretNs=scores[pick] - scores[best]))
    print(json.dumps(dict(ok=True, planSha256=answers["unique", 0]["planSha256"], heldOut=results), indent=2))


if __name__ == "__main__":
    main()
