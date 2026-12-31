"""Authorized captures only. Lock the shared host across all phases and validate on release."""
import argparse
import fcntl
from pathlib import Path
import subprocess
import sys

import capture as c


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--lock", type=Path, required=True, help="existing coordinator's absolute shared lock")
    cli.add_argument("--hold", type=Path, required=True, help="active lab reservation marker")
    cli.add_argument("--approved", action="store_true", required=True, help="only after coordinator grants this slot")
    cli.add_argument("archive", type=Path)
    cli.add_argument("output", type=Path)
    args = cli.parse_args()
    c.require(args.lock.is_absolute() and args.lock.is_file() and not args.lock.resolve().is_relative_to(c.ROOT),
              "expected the real shared lock outside the private extraction")
    out = args.output.resolve()
    pin = c.run.load(out / "pins.json")
    c.require(pin == c.identity(out, args.archive), "drift since pin")
    c.require(not any((out / name).exists() for name in
                      ("check.jsonl", "A.jsonl", "B.jsonl", "evidence.json.gz", "summary.json")), "used directory")
    with args.lock.open("rb") as shared:
        fcntl.flock(shared, fcntl.LOCK_EX)
        c.require(args.hold.is_file(), "no reservation")
        cpu = subprocess.check_output(["top", "-l", "2", "-s", "1", "-n", "0"], text=True)
        print(*[line for line in cpu.splitlines() if line.startswith(("CPU usage:", "Load Avg:"))],
              sep="\n", flush=True)
        c.require(args.hold.is_file(), "reservation lost")
        subprocess.run([sys.executable, "-B", c.HERE / "capture.py", "measure", out,
                        "--archive", args.archive], check=True)
    print("RELEASED", flush=True)


if __name__ == "__main__":
    main()
