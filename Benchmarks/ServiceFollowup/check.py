"""No-clock conformance of Quote plus independent held-read AsyncBench checks."""
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "Benchmarks/MatchedNext/Service"))
import service
from run import ARMS, digest, require


def controls(out):
    def execute(*args):
        if Path("/private/tmp/give-next.MXkuG1tV/HOLD").exists():
            sys.exit("HOLD")
        return subprocess.check_output([out / "checks/Controls", *args], text=True, timeout=30).splitlines()

    folder = out / "inputs"
    folder.mkdir(exist_ok=True)
    for case in service.cases():
        path = folder / case.file
        if not path.exists():
            path.write_bytes(case.data)
        expected = service.oracle(case)
        for arm in ARMS:
            require(digest(path) == case.sha, "changed input")
            require(tuple(execute(arm, path, case.name)) == expected, (case.name, arm))
            require(digest(path) == case.sha, "mutated input")
        print("PASS both", case.name, expected[0])
    for line in execute():
        print(line)


if __name__ == "__main__":
    controls(Path(sys.argv[1]).resolve())
