# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise one pinned dependency across tariff regions. A group pass never counts as a whole pass."""
import argparse
from collections import Counter
import hashlib
import json
import os
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

from catalog import generator, ports, read_catalog
from replay import check, write_source


ENV = dict(os.environ, DOTNET_GCHeapHardLimit="100000000")
CASES = ("unused", "live", "private", "signature")


def module(folder, case):
    multiplier = 4 if case == "private" else 3
    params, adjustment = (",int extra", "+extra") if case == "signature" else ("", "")
    source = (f"namespace Common;\nprivate int Cost(int n){{return n*{multiplier};}}\n"
              f"public int Rate(int n{params}){{return Cost(n){adjustment};}}\n"
              "public int Bonus(int n){return n+30;}\n")
    path = write_source(folder, "Common", source)
    data = subprocess.check_output(["dotnet", ports["LIB"], "pack", "Common", path],
                                   cwd=folder, timeout=60, env=ENV)
    target = folder / "Common.json"
    target.write_bytes(data)
    return target, hashlib.sha256(data).hexdigest()


def sources(folder, zones, case):
    for zone in zones:
        schedule = generator["schedule"](zone)
        schedule.insert(1, "import Common;")
        if case != "unused":
            call = "Rate(sheets,7)" if case == "signature" else "Rate(sheets)"
            schedule[schedule.index("    return sheets * 3;")] = f"    return {call};"
        entries = generator["entries"](zone)
        check(len(schedule)+len(entries) == 4001, "tariff generator changed")
        for part, lines in (("schedule", schedule), ("entries", entries)):
            path = folder / f"{part}{zone}.gv"
            path.write_text("\n".join(lines)+"\n")
            yield path


def build(folder, zones, files, pin, error=None):
    app = folder / "shared.gvc"
    with app.open("wb") as output:
        proc = subprocess.run(["dotnet", ports["LIB"], "package", "--catalog",
                               "--units", str(len(files)+1), "--source-bytes", str(16 << 20),
                               "--declarations", str(33*len(zones)+3), "--module", *pin, *files],
                              cwd=folder, stdout=output, stderr=subprocess.PIPE, timeout=300, env=ENV)
    if not proc.returncode:
        check(error is None, "stale source accepted")
        return app, None
    reason = proc.stderr.decode().strip()
    check(proc.returncode == 1 and not app.stat().st_size, (proc.returncode, reason[:500]))
    if error:
        check(error in reason, reason[:500])
    else:
        check("Package exceeds 16 MiB." in reason, reason[:500])
    return None, reason.splitlines()[0].replace(str(folder)+os.sep, "")


def verify(app, zones, case):
    definitions = Counter()
    edges = Counter()
    slots = families = routes = 0
    fingerprints = {}
    for part in read_catalog(app):
        families += 1
        routes += len(part["exports"])
        check(all(name.startswith("Shops.") for name in part["exports"]), "leaked dependency")
        for body in part["bodies"]:
            export, = body["exports"]
            name = export["name"]
            definitions[name] += 1
            fingerprints[name] = hashlib.sha256(json.dumps(body, sort_keys=True).encode()).digest()
            for item in export["plan"]["steps"]:
                slots += 1
                op = item["activity"]["name"]
                if op.startswith("call."):
                    edges[op[5:]] += 1
    live = case != "unused"
    check(families == (1 if live else len(zones)) and routes == len(zones)*4, (families, routes))
    check(len(definitions) == 32*len(zones)+2*live and max(definitions.values()) == 1, definitions.most_common(2))
    check(definitions["Common.Bonus"] == 0 and definitions["Common.Cost"] == definitions["Common.Rate"] == int(live),
          "library reachability")
    check(edges["Common.Rate"] == len(zones)*live and edges["Common.Cost"] == int(live), "lost call sites")
    data, expected = ports["requests"](zones)
    for key, (value, failure) in expected.items():
        if failure is None:
            delta = int(key.split("-")[-1]) if case == "private" else 7 if case == "signature" else 0
            expected[key] = (str(int(value)+delta), None)
    for flags in ([], ["--checked"]):
        replies = subprocess.run(["dotnet", ports["HOST"], "--serve", app, "--catalog", *flags],
                                 input=data, stdout=subprocess.PIPE, check=True, timeout=300, env=ENV)
        ports["verify"](replies.stdout, expected)
    return dict(families=families, routes=routes, bodies=len(definitions), slots=slots,
                calls=sum(edges.values()), sharedBodies=2*int(live), sharedCalls=edges["Common.Rate"],
                bytes=app.stat().st_size, repliesPerMode=len(expected)), fingerprints


def compare(case, fingerprints, baseline):
    if case != "live":
        changed = {name for name in fingerprints.keys() | baseline.keys() if fingerprints.get(name) != baseline.get(name)}
        if case == "private":
            check(changed == {"Common.Cost"}, changed)
        if case == "signature":
            check(changed == {"Common.Rate"} | {name for name in baseline if name.endswith(".BaseCost")}, changed)
        return len(changed)
    return 0


def exercise(folder, through):
    groups = {}
    baseline = {}
    blocked = False
    for tier in ports["TIERS"]:
        if tier > through:
            break
        zones = range(tier//4000)
        for case in CASES:
            pin = module(folder, case)
            row = dict(regions=len(zones), case=case, lines=4001*len(zones)+4, pin=pin[1])
            if case == "signature":
                # The previous case left all client units using the old arity.
                stale = list(sources(folder, zones, "live"))
                _, row["staleClient"] = build(folder, zones, stale, pin, "MS5107")
            files = list(sources(folder, zones, case))
            app, reason = build(folder, zones, files, pin)
            if app:
                stats, fingerprints = verify(app, zones, case)
                if case == "live":
                    baseline[len(zones)] = fingerprints
                if case != "unused":
                    stats["changedBodies"] = compare(case, fingerprints, baseline[len(zones)])
                if len(zones) == 25:
                    groups[case, 0] = stats
                row.update(status="verified", **stats)
            else:
                blocked = True
                row.update(status="blocked", phase="entry package assembly", reason=reason, emittedBytes=0)
                # Independent, reusable evidence for each disjoint 25-region group.
                # These repeat the shared bodies and cannot implement one catalog.
                totals = Counter()
                for start in range(0, len(zones), 25):
                    if (case, start) not in groups:
                        group = range(start, start+25)
                        piece, _ = build(folder, group, files[start*2:(start+25)*2], pin)
                        stats, fingerprints = verify(piece, group, case)
                        if case == "live":
                            baseline[("group", start)] = fingerprints
                        stats["changedBodies"] = compare(case, fingerprints, baseline[("group", start)])
                        groups[case, start] = stats
                    totals.update(groups[case, start])
                row.update(independentGroups=dict(totals), duplicateBodies=totals["sharedBodies"]-2)
            print(json.dumps(row), flush=True)
    return blocked


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--through", type=int, choices=ports["TIERS"], default=100000)
    parser.add_argument("--require-whole", action="store_true")
    args = parser.parse_args()
    with TemporaryDirectory() as tmp:
        if exercise(Path(tmp), args.through) and args.require_whole:
            raise SystemExit("At least one connected catalog could not be assembled.")
