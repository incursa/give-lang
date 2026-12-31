"""Run one verified revision of the Preview campaign, sequentially and offline."""
import argparse
from datetime import datetime, timezone
import gzip
from hashlib import sha256
import json
import os
from pathlib import Path
import subprocess
import sys
import tarfile

from capture import revision, SUITES
from extras import verify
from resources import require

HERE = Path(__file__).resolve().parent
BASE = "8c23050fee40cbcdc9744336b7badf5eb8dc5639"
COMMON = ("lab", "resources", "scaling", "extras")
PREVIEW = ("domain", "service", "demand", "editor")


def now():
    return datetime.now(timezone.utc).isoformat()


def sha(path):
    return sha256(path.read_bytes()).hexdigest()


def measure(archive, folder, part, settings):
    def run(script, *args, cwd=HERE.parents[1]):
        subprocess.run([sys.executable, "-Bu", script, *args], cwd=cwd, check=True)

    if part == "lab":
        run(HERE / "capture.py", archive, folder / "lab", "--score-cache", settings.score_cache,
            "--lab-cache", settings.lab_cache, "--wheel", settings.wheel)
    elif part == "resources":
        run(HERE / "resources.py", "--root", folder / "lab", "--out", folder / "resources.json")
    elif part == "scaling":
        run(HERE / "scaling.py", folder / "lab/ScoreCapture", "--out", folder / "scaling.json")
    elif part == "extras":
        run(HERE / "extras.py", archive, folder / "extras", "--ninja", settings.ninja, "--with-rust")
    else:
        source = folder / "preview"
        if not source.exists():
            source.mkdir()
            subprocess.run(["tar", "-xf", archive], cwd=source, check=True)
        verify(source, archive)
        path = source / "Benchmarks/Preview"
        if part == "editor":
            run(path / "Project/measure.py", "--out", folder / "editor.json", cwd=source)
        elif part == "demand":
            run(path / "Demand/measure.py", "--out", folder / "demand.json", cwd=source)
        elif part == "domain":
            run(path / "Domain/measure.py", folder / "domain", "--build", "--out", folder / "domain.json", cwd=source)
        elif part == "service":
            run(path / "Service/drive.py", folder / "service", "--build", "--out", folder / "service.json.gz", cwd=source)
        else:
            raise ValueError(part)
        verify(source, archive)


def collect(folder, output, state):
    """Copy raw samples and validation records. Retain binary caches in the lab."""
    sources = {suite: folder / "lab" / suite / "tmp" / ("scorecard.json" if suite == "ScoreCapture" else "more.json")
               for suite in SUITES}
    sources.update({part: folder / (part + ".json") for part in ("resources", "scaling")})
    extra = folder / "extras"
    for name in ("cpu", "jq", "stage1", "stage2", "ninja", "multi", "meta"):
        sources[name] = extra / (name + ".json")
    if state["revision"] != BASE:
        sources.update({name: folder / (name + (".json.gz" if name == "service" else ".json")) for name in PREVIEW})
    report = json.loads(sources["ScoreCapture"].read_bytes())
    require(report["revision"] == state["revision"] and report["archive_sha256"] == state["archive"],
            "Wrong primary capture")
    meta = json.loads(sources["meta"].read_bytes())
    require(meta["revision"] == state["revision"] and meta["archive"] == state["archive"],
            "Wrong additional controls")
    for name, value in meta["files"].items():
        require(sha(extra / name) == value, "Changed control data " + name)
    output.mkdir(parents=True)
    pins = {}
    for label, source in sources.items():
        raw = source.read_bytes()
        # JSON used by the original comparator stays directly readable.
        if label in SUITES:
            name = label + ".json"
        else:
            name = label + ".json.gz"
            if source.suffix != ".gz":
                raw = gzip.compress(raw, mtime=0)
        (output / name).write_bytes(raw)
        pins[name] = sha256(raw).hexdigest()
    (output / "manifest.json").write_text(json.dumps(state | dict(files=pins), indent=2) + "\n")
    print("PASS archived", len(pins), "verified data files in", output)


def campaign(args):
    archive, folder = args.archive, args.work
    rev = revision(archive)
    phases = COMMON + (PREVIEW if rev != BASE else ())
    folder.mkdir(parents=True, exist_ok=True)
    manifest = folder / "campaign.json"
    with tarfile.open(archive) as tar:
        source = tar.pax_headers.get("give.source", "commit")
    header = dict(schema="give.preview.measurements.v1", revision=rev, source=source,
                  archive=sha(archive), driver=sha(Path(__file__)))
    state = json.loads(manifest.read_bytes()) if manifest.exists() else header | dict(phases={})
    require(all(state[k] == v for k, v in header.items()), "Changed driver or source. Choose a new work directory.")
    os.environ.update(MSBUILDDISABLENODEREUSE="1", CARGO_NET_OFFLINE="true", DOTNET_CLI_TELEMETRY_OPTOUT="1")
    for phase in phases:
        if phase in state["phases"]:
            continue
        print("START", phase, rev, flush=True)
        started = now()
        measure(archive, folder, phase, args)
        state["phases"][phase] = dict(started=started, finished=now())
        temp = folder / "campaign.tmp"
        temp.write_text(json.dumps(state, indent=2))
        temp.replace(manifest)
    collect(folder, args.out, state)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("archive", "work", "out"):
        parser.add_argument(name, type=Path)
    for name in ("score-cache", "lab-cache", "wheel", "ninja"):
        parser.add_argument("--" + name, required=True, type=Path)
    options = parser.parse_args()
    for key, value in vars(options).items():
        setattr(options, key, value.resolve())
    campaign(options)
