"""Keep the historical survey's shorter series separate from the primary comparisons."""
import argparse
from datetime import timedelta
import gzip
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from evidence import HERE, ORDER, clock, digest, history, parse, require

SURVEY = HERE.parent / "Survey"
REPORTS = ("tmp/survey/compiler.out", "tmp/survey/async.out", "tmp/survey/clr.out")
PUBLIC_SCHEMA = "give.preview.survey-public.v1"
TASK_COMMANDS = {"taskbuild", "tasks", "index", "shapes", "scheduling"}


def check(data, manifest):
    doc = data["snapshot"]
    series = doc["series"]
    public = doc["schema"] == PUBLIC_SCHEMA
    require((public or doc["schema"] == "give.history.v1") and digest(history.canonical(series)) == doc["sha256"],
            "Different history seal")
    index = history.validate(series)
    require(series["source_revision"] == manifest["revision"] and series["source_sha256"] == manifest["archive"],
            "Different campaign revision")
    families = {r["family"] for r in index.values()}
    if public:
        retained = {r["evidence"] for r in index.values()} | set(REPORTS)
        require("taskbench" not in families and set(series["evidence_sha256"]) == retained,
                "Unexpected evidence in public survey")
    require((len(index), len(families)) == ((585, 26) if public else (717, 27))
            and sum(r["comparable"] for r in index.values()) == 426, "Incomplete workload coverage")
    require(set(data["summaries"]) == set(REPORTS) and
            all(digest(data["summaries"][k].encode()) == series["evidence_sha256"][k] for k in REPORTS),
            "Changed summary-only report")
    for name, pin in series["overlay"].items():
        require(Path(name).name == name and digest((SURVEY / name).read_bytes()) == pin, "Different survey driver")
    commands = (SURVEY / "series-cases.txt").read_text().replace("{revision}", series["revision"]).splitlines()
    require(len(commands) == 57, "Changed survey cases")
    if public:
        commands = [c for c in commands if c.split()[0] not in TASK_COMMANDS]
        require(len(commands) == 52, "Changed public survey cases")
    for expected, row in zip(commands, data["commands"], strict=True):
        require(row["name"] + " " + row["command"] == expected and row["code"] == 0 and row["elapsed"] > 0,
                "Changed or failed survey command")
        clock(row["time"])
    return series


def filename(root, name):
    return root / "survey" / (name + ".json.gz")


def read(root, name):
    path = filename(root, name)
    public = name in ORDER and filename(root, name + "-public").exists()
    if public:
        require(not path.exists(), "Mixed public and complete survey captures")
        path = filename(root, name + "-public")
    data = parse(gzip.decompress(path.read_bytes()))
    if name in ORDER:
        require((data["snapshot"]["schema"] == PUBLIC_SCHEMA) == public, "Wrong survey filename")
    return data


def save(root, name, workspace):
    require(not filename(root, name + "-public").exists(), "Use a separate directory for complete captures")
    source = workspace / "tmp"
    with TemporaryDirectory(dir=source) as folder:
        output = Path(folder) / "history.json"
        history.freeze(history.read(source / "series.json"), workspace, output)
        data = dict(snapshot=parse(output.read_bytes()),
                    summaries={k: (workspace / k).read_bytes().decode() for k in REPORTS},
                    commands=[parse(line) for line in (source / "survey/runs.jsonl").read_bytes().splitlines()])
    check(data, parse((root / name / "manifest.json").read_bytes()))
    payload = history.canonical(data)
    require(b"/Users/" not in payload and b"/home/" not in payload, "Unexpected local path")
    path = filename(root, name)
    path.parent.mkdir(exist_ok=True)
    with path.open("xb") as out:
        out.write(gzip.compress(payload, mtime=0))
    print("Saved", path, data["snapshot"]["sha256"])


def compare(root):
    runs, end, schemas = {}, None, set()
    for name in ORDER:
        doc = read(root, name)
        schemas.add(doc["snapshot"]["schema"])
        require(len(schemas) == 1, "Mixed public and complete survey captures")
        runs[name] = check(doc, parse((root / name / "manifest.json").read_bytes()))
        first, last = doc["commands"][0], doc["commands"][-1]
        require(end is None or end < clock(first["time"]), "Survey order or overlap")
        end = clock(last["time"]) + timedelta(seconds=last["elapsed"])
    require(len({d["host_sha256"] for d in runs.values()}) == len({d["survey_sha256"] for d in runs.values()}) == 1,
            "Different host or survey")
    a, b = [history.compare(runs["baseline-" + s], runs["preview-" + s]) for s in "ab"]
    flagged = []
    for x, y in zip(a["rows"], b["rows"], strict=True):
        require(x["id"] == y["id"], "Different case IDs")
        # Screen even noisy medians. These are investigation leads only.
        if all(row["status"] not in ("descriptive", "incompatible", "added", "missing")
               and row["after"] > row["before"] * 1.1 for row in (x, y)):
            flagged.append(dict(id=x["id"], a=x, b=y))
    return dict(a=a, b=b, publicSubset=PUBLIC_SCHEMA in schemas, repeatedIncreases=flagged)


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--evidence", type=Path, default=HERE / "evidence")
    cli.add_argument("--save", choices=ORDER, help="Freeze a complete survey with --workspace")
    cli.add_argument("--workspace", type=Path)
    cli.add_argument("--json", type=Path)
    args = cli.parse_args()
    if args.save and args.workspace and not args.json:
        save(args.evidence, args.save, args.workspace)
    elif not args.save and not args.workspace:
        result = compare(args.evidence)
        if result["publicSubset"]:
            print("Public survey subset, excluding Task Bench")
        print("A", result["a"]["summary"])
        print("B", result["b"]["summary"])
        print("Repeated median increases >10% including noisy series", len(result["repeatedIncreases"]))
        for row in result["repeatedIncreases"]:
            print(row["id"], *(row[k]["status"] for k in "ab"))
        if args.json:
            with args.json.open("x") as out:
                json.dump(result, out, indent=2, allow_nan=False)
    else:
        cli.error("Use --save NAME with --workspace RUN or compare the four captures with optional --json PATH")
