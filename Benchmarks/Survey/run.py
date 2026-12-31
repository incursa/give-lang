"""Run the local survey in manifest order, with one timing driver at a time."""
import argparse
import datetime
import fcntl
import json
import os
from pathlib import Path
import shlex
import subprocess
import sys
import time

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "tmp/survey"
LOG = OUT / "runs.jsonl"


def cases(revision=None):
    entries = {}
    manifest = "series-cases.txt" if revision else "cases.txt"
    for line in Path(__file__).with_name(manifest).read_text().splitlines():
        if not line.strip() or line.startswith("#"):
            continue
        key, command = line.split(maxsplit=1)
        if key in entries or not key.isidentifier():
            raise ValueError(f"Invalid or duplicate case {key}")
        entries[key] = command.replace("{revision}", revision or "")
    return entries


def run(name, command):
    start = time.monotonic()
    info = dict(name=name, command=command, load=os.getloadavg(),
                time=datetime.datetime.now().astimezone().isoformat())
    print(info["time"], name, flush=True)
    with (OUT / f"{name}.out").open("w") as out, (OUT / f"{name}.err").open("w") as err:
        try:
            result = subprocess.run(shlex.split(command), stdout=out, stderr=err)
            code = result.returncode
        except OSError as error:
            print(error, file=err)
            code = 127
    info.update(code=code, elapsed=time.monotonic() - start)
    with LOG.open("a") as log:
        print(json.dumps(info), file=log)
    print(code, round(info["elapsed"], 1), flush=True)
    return code


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("names", nargs="*", help="subset to run after prerequisites")
    parser.add_argument("--resume", action="store_true", help="skip successful unchanged commands")
    parser.add_argument("--list", action="store_true", help="list commands without executing them")
    parser.add_argument("--series-revision", help="use the regression series command list")
    args = parser.parse_args()
    if args.series_revision:
        if any(c not in "0123456789abcdef" for c in args.series_revision):
            parser.error("expected lowercase hexadecimal revision")
        os.environ["SERIES_ROI_REPEAT"] = "9"
    entries = cases(args.series_revision)
    unknown = set(args.names) - entries.keys()
    if unknown:
        parser.error(f"unknown cases {sorted(unknown)}")
    if args.list:
        for name, command in entries.items():
            print(name, command)
        return
    os.chdir(ROOT)
    OUT.mkdir(exist_ok=True, parents=True)
    os.environ.update(DOTNET_PROCESSOR_COUNT="2", DOTNET_CLI_TELEMETRY_OPTOUT="1",
                      DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true", NuGetAudit="false",
                      PYTHONDONTWRITEBYTECODE="1", TMPDIR=str(ROOT / "tmp") + "/")
    failed = []
    with (OUT / "lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        last = {}
        if args.resume and LOG.exists():
            for line in LOG.read_text().splitlines():
                item = json.loads(line)
                last[item["name"]] = item
        for name, command in entries.items():
            if args.names and name not in args.names:
                continue
            prev = last.get(name, {})
            if (prev.get("code") == 0 and prev["command"] == command
                    and (OUT / f"{name}.out").exists()):
                continue
            if run(name, command):
                failed.append(name)
    if failed:
        sys.exit(f"Failed {failed}. See {OUT} for logs.")


if __name__ == "__main__":
    main()
