"""Measure frontend verification in fresh processes and compiler/LSP edits in retained processes."""
import argparse
from datetime import datetime, timezone
import json
from pathlib import Path
import subprocess
import sys
import tempfile
from time import perf_counter_ns

from check import build, generate, PROBE, ROOT
from editor import run as editor_session

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from resources import observe, require


def probe(folder, mode):
    with observe() as usage:
        before = perf_counter_ns()
        result = subprocess.check_output(["dotnet", PROBE, folder, mode], cwd=ROOT, timeout=180)
        end = perf_counter_ns()
    return json.loads(result) | usage[0] | dict(processMs=(end - before) / 1e6)


def measure(folder):
    build()
    result = dict(sources=generate(folder), started=datetime.now(timezone.utc).isoformat(),
                  sdk=subprocess.check_output(["dotnet", "--version"], text=True).strip(), cold=[])
    original = probe(folder, "--cold")
    keys = ("runtime", "files", "lines", "entries", "definitions", "slots", "maximum", "bytes", "digest")
    result["model"] = {key: original[key] for key in keys}
    for i in range(100):
        sample = probe(folder, "--cold")
        require(all(sample.pop(k) == original[k] for k in keys), "Model changed in a cold build")
        result["cold"].append(sample)
        if (i + 1) % 10 == 0:
            print("PASS", i + 1, "clean frontends", flush=True)
    warm = probe(folder, "--measure")
    require(all(warm["cold"][k] == original[k] for k in keys) and len(warm["samples"]) == 100,
            "Model changed on warm verification")
    result["warm"] = warm
    with observe() as usage:
        session = editor_session(folder, 100)
    result["editor"] = session | usage[0]
    result["finished"] = datetime.now(timezone.utc).isoformat()
    print("PASS 100 incremental builds and 100 editor trials", flush=True)
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    require(not args.out.exists(), "Choose a fresh output file")
    (ROOT / "tmp").mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ROOT / "tmp", prefix="measure-project-") as tmp:
        evidence = measure(Path(tmp) / "sources")
    args.out.write_text(json.dumps(evidence, separators=(",", ":"), allow_nan=False))
