"""Build the Slot 05 driver with its existing held-provider path enabled in a separate folder."""
from pathlib import Path
import shutil
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[2]
FILES = (
    "Benchmarks/ServiceAttribution/Attribution.csproj",
    "Benchmarks/ServiceAttribution/Matched.cs",
    "Benchmarks/ServiceAttribution/Checks.cs",
    "Benchmarks/ServiceAttribution/build.sh",
    "Benchmarks/ServiceLatency/Program.cs",
    "Benchmarks/MatchedNext/Service/Driver.cs",
    "Experiments/Runtime/CallbackTrace.cs",
)


def stage(work):
    dest = work / "variants"
    dest.mkdir()
    for item in FILES:
        path = dest / item
        path.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(ROOT / item, path)
    # Only change the mode admission guard. Job.Run, Job.Release, clocks and arms are shared.
    script = dest / "Benchmarks/ServiceAttribution/build.sh"
    text = script.read_text()
    guard = '("quote-ready" or "quote-skip")'
    if text.count(guard) != 1:
        raise ValueError("review earlier driver admission")
    script.write_text(text.replace(guard, '("quote-ready" or "quote-skip" or "quote-held")'))
    for name in ("temp", "home", "packages", "feed", "Quote", "extra"):
        (dest / name).symlink_to(work / name, target_is_directory=True)
    subprocess.run(["sh", script, dest], cwd=dest, check=True)


if __name__ == "__main__":
    for name in sys.argv[1:]:
        stage(Path(name).resolve())
