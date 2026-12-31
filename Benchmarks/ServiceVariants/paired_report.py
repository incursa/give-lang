"""Render a pinned two-build service capture offline after its own validator passes."""
import gzip
import json
import re
from statistics import median

from run import require, sha, encode


def pct(x):
    return f"{100*(x-1):+.2f}%"


def interval(v, fmt=pct):
    return f'{fmt(v["median"])} [{fmt(v["low"])}, {fmt(v["high"])}]'


def label(row):
    return row["mode"].split("-")[1].title() + " | " + row["runtime"].upper()


def values(row, arm, metric="ns", digits=2):
    return " → ".join(f'{row["arms"][b+"-"+arm][metric]["median"]:.{digits}f}' for b in ("baseline","candidate"))


def report(path, digest, manifest, replay, admission, introduction):
    rows = replay(path, digest)
    raw = json.loads(gzip.decompress(path.read_bytes()))
    require(sha(encode({k: raw[k] for k in ("pins", "checks")}) + b"\n") == manifest, "manifest")
    idle = [float(re.search(r"([0-9.]+)% idle", sample[point][-1]).group(1))
            for sample in raw["cpu"] for point in ("before", "after")]
    print(introduction)
    print("""## Time per request

Each arrow gives the median of 12 process medians of batch means, seq → candidate, in ns. Each change is the median of 12 paired ratios. Brackets show sorted positions 3 and 10. The flag requires a change of at least 5% and an exploratory interval excluding zero change.

| Case | Mode | Give | Give change | Faster pairs | Flag | Direct C# | Matched C# |
| --- | --- | ---: | ---: | ---: | --- | ---: | ---: |""")
    for r in rows:
        t = r["builds"]["give"]["ratio"]
        flag = ("faster" if t["median"] < 1 else "slower") if t["flag"] else "—"
        print(f'| {label(r)} | {values(r,"give")} | {interval(t)} | {sum(x < 1 for x in t["raw"])}/12 | '
              f'{flag} | {values(r,"direct")} | {values(r,"matched")} |')
    print("""
## Control drift, order and CPU

Odd blocks start with the baseline. Even blocks reverse the preceding launch order. CPU is process user plus system time, measured separately from elapsed time.

| Case | Mode | Direct change | Matched change | Give odd / even | Give CPU ns | Give CPU change |
| --- | --- | ---: | ---: | ---: | ---: | ---: |""")
    for r in rows:
        c = r["builds"]
        t = c["give"]["ratio"]
        print(f'| {label(r)} | {interval(c["direct"]["ratio"])} | {interval(c["matched"]["ratio"])} | '
              f'{pct(t["odd"])} / {pct(t["even"])} | {values(r,"give","cpu_ns")} | {interval(c["give"]["cpuRatio"])} |')
    print("""
## Paired residuals

Each ratio compares Give with C# within the candidate block. Negative differences mean Give took less time. The range spans all candidate process medians.

| Case | Mode | Give / direct | Give / matched | Give − matched ns before → after | Give range after, ns |
| --- | --- | ---: | ---: | ---: | ---: |""")
    for r in rows:
        d, m = (r["residuals"]["give-" + arm] for arm in ("direct", "matched"))
        ns = r["arms"]["candidate-give"]["ns"]
        fmt = "{:.3f}".format
        print(f'| {label(r)} | {interval(d["candidate"]["ratio"],fmt)} | '
              f'{interval(m["candidate"]["ratio"],fmt)} | {m["baseline"]["ns"]["median"]:.2f} → '
              f'{m["candidate"]["ns"]["median"]:.2f} | {ns["minimum"]:.2f}–{ns["maximum"]:.2f} |')
    print("""
## Managed bytes per request

Process-wide counters include the harness. Each paired Give change was constant across its 12 blocks. No live object inspection was used.

| Case | Mode | Give | Give change | Direct C# | Matched C# | Candidate Give − matched |
| --- | --- | ---: | ---: | ---: | ---: | ---: |""")
    for r in rows:
        b = r["builds"]["give"]["bytes"]
        require(b["minimum"] == b["maximum"], "allocation variation")
        print(f'| {label(r)} | {values(r,"give","managed_bytes",4)} | {b["median"]:+.6f} | '
              f'{values(r,"direct","managed_bytes",4)} | {values(r,"matched","managed_bytes",4)} | '
              f'{r["residuals"]["give-matched"]["candidate"]["bytes"]["median"]:+.4f} |')
    pins = raw["pins"]
    print(f"""
## Identity and replay

Apple M4 Pro arm64, .NET 10.0.16, SDK 10.0.302, one logical processor with tiering off. Second CPU snapshots around the 12 blocks ranged from {min(idle):.2f}% to {max(idle):.2f}% idle with median {median(idle):.2f}%. Each capture retains 288 serial launches and 4,608 measured batches covering 37,748,736 requests. First traversals and warmups are separate. No retries or filtering. Individual clocks are quantized. The intervals do not account for dependence across blocks or multiple comparisons.

Source b100aebbecf4087dd3efb3c330590678d808e6d5. Both arms use seq. Only the candidate adds the remaining overlays in order. The first checksum in the following list is seq.

{" → ".join(pins["patches"])}

| Build | MatchedFlows.dll | Monad.Runtime.dll |
| --- | --- | --- |""")
    for b in ("baseline", "candidate"):
        files = pins["builds"][b]["files"]
        print(f'| {b} | {files["jit/MatchedFlows.dll"]} | {files["jit/Monad.Runtime.dll"]} |')
    print(f"""
Manifest SHA-256 {manifest}. Bundle SHA-256 {digest}.

~~~sh
dir=Benchmarks/{path.parent.name}
python3 -B "$dir/{path.name.split('.')[0]}.py"
python3 -B "$dir/{admission}.py" --replay "$dir/{path.name}" --sha256 {digest}
~~~

The second command reconstructs the full summary, including all paired ratios, raw block estimates, first traversals, allocation and CPU contrasts.""")
