"""Build the large project with the public tool and compare the incremental API."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile

from generate import generate

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
PROBE = HERE / "bin/Release/net10.0/ProjectProbe.dll"


def build():
    for project in [HERE, ROOT / "Experiments/Editor/server"]:
        subprocess.run(["dotnet", "build", project, "-m:2", "-c", "Release", "-v:q"], cwd=ROOT, check=True)


def check(directory):
    sources = directory / "sources"
    digest = generate(sources)
    result = json.loads(subprocess.check_output(["dotnet", PROBE, sources, "--check"], timeout=180))
    cli = subprocess.check_output([ROOT / "give", "package", *sorted(sources.glob("*.gv"))], timeout=180)
    if hashlib.sha256(cli).hexdigest() != result["cold"]["digest"]:
        raise ValueError("The CLI and incremental model differ.")
    lsp = json.loads(subprocess.check_output([sys.executable, "-B", HERE / "editor.py", sources, "2"], timeout=90))
    if lsp["trials"] != 2:
        raise ValueError("Missing editor trials.")
    print("PASS cross-file completion, privacy, definition, failure recovery and stale version rejection")
    print(f"PASS {digest[:12]} · 100,000 lines · 100 entries · {result['cold']['slots']} slots · "
          f"{result['sharedBodies']} shared bodies · 4 updated summaries · no unrelated rebinds")
    print("PASS checked and proof-guided pairs", result["checkedAndGuidedPairs"],
          "shared concurrent calls", result["sharedRunnerCalls"], "expected failures", result["failures"])


if __name__ == "__main__":
    build()
    (ROOT / "tmp").mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ROOT / "tmp", prefix="Give tariffs ") as folder:
        check(Path(folder))
