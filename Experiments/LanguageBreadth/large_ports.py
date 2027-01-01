# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Generate 100k-line groups, test every route and try the combined package at each tier.

Run the Library and RequestHost builds in Limits.md first. The default tier is
100k. Pass --through 500000 or --through 1000000 for the larger exercises.
A blocked combined build is reported separately. Use --require-whole to gate it.
"""
import argparse
import hashlib
import json
from pathlib import Path
import runpy
import subprocess
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[2]
LIB = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
HOST = ROOT / "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll"
TIERS = (100000, 500000, 1000000)
SHIPPING = ("Pickup", "Local", "Mail", "Express")


def requests(zones):
    rows = []
    expected = {}
    for zone in zones:
        for service, name in enumerate(SHIPPING):
            entry = f"Shops.Zone{zone:02}.{name}"
            for sheets in (0, 19, 20, 499, 500, 10000, 10001):
                key = f"{entry}-{sheets}"
                rows.append(json.dumps(dict(id=key, entry=entry, args=[str(sheets)])))
                if not 1 <= sheets <= 10000:
                    expected[key] = (None, "Contract")
                    continue
                # A complete five-rate cycle costs 15. Avoid copying the band logic.
                cycles, rest = divmod(min(480, sheets // 20), 5)
                fees = 15 * cycles + sum(1 + (2 * (zone + k)) % 5 for k in range(1, rest + 1))
                cents = sheets * 3 + fees + service * (150 if sheets < 500 else 200)
                expected[key] = (str(cents), None)
    return ("\n".join(rows) + "\n").encode(), expected


def verify(data, expected):
    pending = expected.copy()
    for line in data.splitlines():
        reply = json.loads(line)
        want = pending.pop(reply["id"])
        if (reply["value"], reply["failure"]) != want or reply["calls"] or reply["publication"] is not None:
            raise ValueError((reply, want))
    if pending:
        raise ValueError(f"Missing {len(pending)} replies")


def build(folder, files, zones, combined=False):
    package = folder / "routes.json"
    with package.open("wb") as out:
        p = subprocess.run(["dotnet", LIB, "package", *files], stdout=out, stderr=subprocess.PIPE,
                           cwd=folder, timeout=300)
    if p.returncode:
        reason = p.stderr.decode().strip()
        limits = ("Expected 1..64 .gv units.", "8 MiB per package", "1024 declarations", "Package exceeds 16 MiB.")
        if combined and p.returncode == 1 and not package.stat().st_size and any(s in reason for s in limits):
            return dict(status="blocked", reason=reason)
        raise RuntimeError(f"Build failed ({p.returncode}) {reason[:500]}")
    payload, expected = requests(zones)
    for flags in ([], ["--checked"]):
        p = subprocess.run(["dotnet", HOST, "--serve", package, *flags], input=payload,
                           stdout=subprocess.PIPE, check=True, timeout=300)
        verify(p.stdout, expected)
    return dict(status="verified", packageBytes=package.stat().st_size, repliesPerMode=len(expected))


def exercise(folder, through):
    source = runpy.run_path(str(ROOT / "Benchmarks/Preview/Project/generate.py"))
    digest = hashlib.sha256()
    files = []
    lines = size = replies = blocked = 0
    for start in range(0, through // 4000, 25):
        zones = range(start, start + 25)
        for zone in zones:
            for part in ("schedule", "entries"):
                name = f"{part}{zone:02}.gv"
                data = ("\n".join(source[part](zone)) + "\n").encode()
                (folder / name).write_bytes(data)
                digest.update(data)
                files.append(name)
                size += len(data)
                lines += data.count(b"\n")
        if lines != zones.stop * 4000:
            raise ValueError("Generator no longer matches the published source tiers")
        group = build(folder, files[-50:], zones)
        replies += group["repliesPerMode"]
        if lines in TIERS:
            whole = group if start == 0 else build(folder, files, range(zones.stop), combined=True)
            blocked += whole["status"] == "blocked"
            print(json.dumps(dict(lines=lines, files=len(files), bytes=size, sha256=digest.hexdigest(),
                                  routes=zones.stop * len(SHIPPING), verifiedGroups=len(files) // 50,
                                  groupRepliesPerMode=replies, whole=whole)), flush=True)
    return blocked


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--through", type=int, choices=TIERS, default=TIERS[0])
    parser.add_argument("--require-whole", action="store_true")
    args = parser.parse_args()
    with TemporaryDirectory() as tmp:
        failures = exercise(Path(tmp), args.through)
    if failures and args.require_whole:
        raise SystemExit(f"{failures} combined tier(s) blocked")
