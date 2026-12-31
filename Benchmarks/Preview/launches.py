"""Preserve and cross-check the original lab commands, outputs, clocks and counter evidence."""
import argparse
import gzip
import json
from pathlib import Path

from evidence import Run, digest, fields, parse, require

SCORE = ("score/queens.json", "survey/matched.out", "survey/matchedaudit.out", "pipelines.json")
MORE = ("T1", "T3", "small", "mixed", "medium", "dense-65536")
PROBES = ("small-probe", "mixed-probe", "medium-probe")
FILES = [*("ScoreCapture/tmp/" + s for s in SCORE),
         *("ScoreMore/tmp/more/" + s + ".json" for s in (*MORE, *PROBES, "verified")),
         "Ripgrep/tmp/ripgrep/evidence.json", "Rollup/tmp/rollup/provenance.json"]


def bundle(lab, run):
    """Only replace the machine-specific working directory. Retain original hashes."""
    hashes, files = {}, {}
    for name in FILES:
        raw = (lab / name).read_bytes()
        hashes[name] = digest(raw)
        clean = raw.replace(bytes(lab), b"@LAB@")
        require(b"/Users/" not in clean and b"/home/" not in clean, "Unexpected machine-local path")
        files[name] = parse(clean)
    return dict(schema="give.preview.launches.v1", revision=run.revision, archive=run.meta["archive"],
                original=hashes, files=files)


def check(doc, run):
    require(doc["schema"] == "give.preview.launches.v1" and doc["revision"] == run.revision and
            doc["archive"] == run.meta["archive"] and doc["files"].keys() == doc["original"].keys() == set(FILES),
            "Launch archive mismatch")
    files, pins = doc["files"], doc["original"]
    for name in SCORE:
        require(run.score["files"]["tmp/" + name] == pins["ScoreCapture/tmp/" + name], "Wrong primary launches")
    verified = files["ScoreMore/tmp/more/verified.json"]
    require(verified["revision"] == run.revision and verified["archive_sha256"] == run.meta["archive"] and
            verified["raw"] == {k + ".json": pins["ScoreMore/tmp/more/" + k + ".json"] for k in (*MORE, *PROBES)},
            "Wrong additional launches")
    rg = "Ripgrep/tmp/ripgrep/evidence.json"
    require(run["Ripgrep"]["provenance"]["raw_sha256"] == pins[rg], "Wrong ripgrep data")
    matched = {}

    def add(key, block, ms, region=None):
        by_block = matched.setdefault(key, {})
        require(type(block) is int and -1 <= block < 9 and block not in by_block and ms > 0 and
                (region is None or 0 < region <= ms), "Wrong clock, block or duplicate")
        by_block[block] = ms, region

    queens, encoder, audit, pipeline = (files["ScoreCapture/tmp/" + k] for k in SCORE)
    require(audit["status"] == "checked" and audit["launches"] == 240 and audit["artifacts_rehashed"] and
            audit["report_sha256"] == pins["ScoreCapture/tmp/survey/matched.out"], "Invalid encoder audit")
    for row in queens["rows"]:
        key = ("queens", "N" + str(row["size"]), row["workers"], row["mode"])
        work = run.primary[key]["work"]
        require(queens["oracle"][str(row["size"])] == work, "Wrong search oracle")
        if row["mode"] in ("jit", "aot"):
            output = row["output"]
            require(fields(output, *work) == work and output["cutoff"] == 3 and output["workers"] == row["workers"],
                    "Different search result")
        add(key, row["block"], row["B_process_ns"] / 1e6, row["A_ms"])
    for group in encoder["runs"]:
        for row in group["rows"]:
            key = ("parsec", group["case"], row["workers"], row["variant"])
            require(all(row[field] == group[field] for field in
                        ("output_sha256", "decisions_sha256", "chunks", "literals")) and
                    fields(group, *run.primary[key]["work"]) == run.primary[key]["work"], "Encoder work")
            add(key, row["block"], row["process_ns"] / 1e6, row["wall_ns"] / 1e6)
    for row in pipeline["launches"]:
        key = ("frames", "gray8") if row["case"] == "frames" else ("jq", row["case"])
        add((*key, 1, row["engine"]), row["block"], row["ns"] / 1e6)
    for name in MORE:
        doc = files["ScoreMore/tmp/more/" + name + ".json"]
        spec = doc["spec"]
        work = run.more[spec["family"], name]
        require(spec["case"] == name and spec["work"] == work["work"] and spec["input_sha256"] == work["input_sha256"],
                "Changed source work")
        for row in doc["launches"]:
            add((spec["family"], name, 1, row["arm"]), row["block"], row["ns"] / 1e6)
    for family, data in (("ripgrep-exists", files[rg]), ("duckdb-rollup", files["Rollup/tmp/rollup/provenance.json"])):
        require(data["revision"] == run.revision, "Additional deployment mismatch")
        for row in data["launches"]:
            case = row["case"]
            spec = run.more[family, case]
            if family == "ripgrep-exists":
                require(data["inputs"][case] == spec["input_sha256"] and row["exit"] == int(case == "missing"),
                        "Incorrect search input or exit")
            else:
                manifest = data["cases"][case]
                require(manifest["input_sha256"] == spec["input_sha256"] and manifest["work"] == spec["work"]
                        and row["stdout"] == manifest["stdout"], "Wrong aggregation work")
            add((family, case, 1, row["engine"]), row["block"], row["ns"] / 1e6)
    expected = run.resources.keys() | {("ripgrep-exists", case, 1, mode) for case in ("first", "last", "missing")
                                       for mode in ("jit-direct", "aot-direct")}
    require(matched.keys() == expected, "Missing measured arms")
    for key, blocks in matched.items():
        require(len(blocks) == 10, "Missing discarded or measured launch")
        f, case, _, engine = key
        if key in run.primary:
            row = run.primary[key]
            times = row["process_ms"]["samples"]
            if "roi_ms" in row:
                require(row["roi_ms"]["samples"] == [blocks[i][1] for i in range(9)], "Different region samples")
        elif engine.endswith("-direct"):
            times = run["Ripgrep"]["provenance"]["direct_control_ms"][case][engine]
        else:
            times = run.more[f, case][engine]
        require(times == [blocks[i][0] for i in range(9)], f"Different process samples {key}")
    return sum(map(len, matched.values()))


def verify(run):
    data = (run.path.parent / "launches" / (run.title + ".json.gz")).read_bytes()
    count = check(parse(gzip.decompress(data)), run)
    return dict(sha256=digest(data), count=count)


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("lab", type=Path, help="The run's work/lab directory")
    cli.add_argument("capture", type=Path, help="Its evidence/baseline-a or equivalent output directory")
    args = cli.parse_args()
    run = Run(args.capture)
    data = bundle(args.lab.resolve(), run)
    count = check(data, run)
    output = run.path.parent / "launches" / (run.title + ".json.gz")
    output.parent.mkdir(exist_ok=True)
    with output.open("xb") as dest:
        dest.write(gzip.compress(json.dumps(data, allow_nan=False, separators=(",", ":")).encode(), mtime=0))
    print("PASS", count, "launches including discards", output)
