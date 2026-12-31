"""Reproduce checked fixture profiles from the archived Round 20 scaling report."""
from decimal import Decimal
from hashlib import sha256
import json
from pathlib import Path
import sys

# The archived scale.py file did not embed its plan. Pin both artifacts together.
REPORT = "3f6c51a4705787f9ab6e26ecf926d65d721a7d89bb0d18cb0b33b4cf260bed57"
PLAN = "489094fcbe462bca510772585fb0254a1fc01b678c1e40934457020ca69aa758"
STAGES = {2: "hash_ticks", 3: "claim_ticks", 7: "prepare_ticks", 9: "write_ticks"}


def extract(report, destination):
    raw = report.read_bytes()
    plan = Path(__file__).parent / "fixtures" / "encode.json"
    if sha256(raw).hexdigest() != REPORT or sha256(plan.read_bytes().replace(b"\r\n", b"\n").strip()).hexdigest() != PLAN:
        raise ValueError("This extractor is only for the matching archived plan and scaling report")
    data = json.loads(raw, parse_float=Decimal)
    destination.mkdir(parents=True, exist_ok=True)
    holdout = {}
    for name in sorted({row["case"] for row in data["samples"]}):
        train = []
        holdout[name] = []
        rows = [r for r in data["samples"] if r["case"] == name and r["requested"] is not None]
        for width in sorted({r["requested"] for r in rows}):
            trials = [r for r in rows if r["requested"] == width]
            if len(trials) != 7:
                raise ValueError("Expected seven shuffled blocks")
            for i, trial in enumerate(trials):
                m = trial["metrics"]
                if m["frequency"] != 10**9 or trial["limit"] != width:
                    raise ValueError("Unexpected clock or limit")
                sample = dict(workers=width, elapsedNs=m["encode_ticks"], cpuNs=int(m["cpu_ms"] * 10**6))
                if i < 4:
                    train.append(dict(**sample, peak=trial["peak"], stageNs={k: m[v] for k, v in STAGES.items()}))
                else:
                    holdout[name].append(sample)
        profile = dict(schema="monad.profile.v1", planSha256=PLAN, scope="stream", workload=name)
        with (destination / (name + ".json")).open("x") as output:
            output.write(json.dumps(profile)[:-1] + ', "samples":[\n')
            output.write(",\n".join(json.dumps(t) for t in train) + "\n]}\n")
    with (destination / "holdout.json").open("x") as output:
        output.write(json.dumps(holdout, indent=2) + "\n")


if __name__ == "__main__":
    extract(Path(sys.argv[1]), Path(sys.argv[2]))
