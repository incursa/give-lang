"""Render one predeclared variant. All inputs are read-only. No service launches."""
import argparse
import gzip
import json
from pathlib import Path
import re
from statistics import median

from series import ARMS, BUILDS, replay, require, run


def pct(value):
    return f"{(value - 1)*100:+.2f}%"


def interval(v, formatter=lambda x: f"{x:.2f}"):
    return f'{formatter(v["median"])} [{formatter(v["low"])}, {formatter(v["high"])}]'


def label(row):
    return row["mode"] + " | " + row["runtime"].upper()


def arms(row, arm, metric="ns", digits=2):
    return " → ".join(f'{row["arms"][build + "-" + arm][metric]["median"]:.{digits}f}' for build in BUILDS)


def render(path, digest, manifest):
    rows = replay(path, digest)
    raw = json.loads(gzip.decompress(path.read_bytes()))
    frozen = {k: raw[k] for k in ("pins", "checks")}
    require(run.sha(run.encode(frozen) + b"\n") == manifest, "manifest hash")
    idle = [float(re.search(r"([0-9.]+)% idle", group[s][-1]).group(1))
            for group in raw["cpu"] for s in ("before", "after")]
    print(f"""# Quote comparison · {raw["pins"]["variant"]}

[Protocol](Protocol.md) · [Controls and reproduction](README.md) · [Raw evidence]({path.name})

## Batch time

Median ns per request across 12 process medians. Changes come from paired ratios within each block. Brackets show sorted positions 3 and 10 of the 12 paired estimates. Direct is ordinary C# without callback isolation. Matched adds a separate compiler-generated asynchronous boundary for each provider. Give runs the emitted service. Skip calls one provider. Ready and held call three, with a pending lookup in held.

| Case | Mode | Direct | Matched | Give | Give change [interval] | 5% flag |
| --- | --- | ---: | ---: | ---: | ---: | --- |
""".rstrip())
    for row in rows:
        r = row["builds"]["give"]["ratio"]
        flag = ("slower" if r["median"] > 1 else "faster") if r["flag"] else "—"
        print(f"| {label(row)} | " + " | ".join(arms(row, a) for a in ARMS)
              + f" | {interval(r, pct)} | {flag} |")
    print("""
## Controls and order

The first two columns of estimates show movement in the C# controls. Odd blocks started with baseline. Even blocks reversed every launch. A sign change between order groups is a reason for caution. CPU uses process user and system counters across the measured batches. It can include work outside the caller thread.

| Case | Mode | Direct change | Matched change | Give odd / even | Give CPU change |
| --- | --- | ---: | ---: | ---: | ---: |""")
    for row in rows:
        c = row["builds"]
        v = c["give"]["ratio"]
        cpu = interval(c["give"]["cpuRatio"], pct) if "cpuRatio" in c["give"] else "limited"
        print(f'| {label(row)} | {interval(c["direct"]["ratio"], pct)} | {interval(c["matched"]["ratio"], pct)} | '
              f'{pct(v["odd"])} / {pct(v["even"])} | {cpu} |')
    print("""
## Residual differences

Candidate ratios compare Give against the two C# arms within the same block. The last columns show the paired median difference in ns per request for each build and the change in that difference. The median of block differences can differ from a difference of medians. Negative changes indicate a smaller residual. Differences include all implementation choices and cannot establish the cost of one instruction.

| Case | Mode | Give / direct | Give / matched | Give − matched before → after | Residual change |
| --- | --- | ---: | ---: | ---: | ---: |""")
    for row in rows:
        m, d = [row["residuals"]["give-" + k] for k in ("matched", "direct")]
        ratios = [interval(r["candidate"]["ratio"], lambda v: f"{v:.3f}") for r in (d, m)]
        print(f'| {label(row)} | {ratios[0]} | {ratios[1]} | '
              f'{m["baseline"]["ns"]["median"]:.2f} → {m["candidate"]["ns"]["median"]:.2f} | '
              f'{interval(m["change_ns"])} |')
    print("""
## Managed bytes per request

Process-wide counters include the harness. Values are paired by block without background subtraction. The original first traversal and four warmups contribute no bytes to this statistic. Live object layouts were not measured.

| Case | Mode | Direct | Matched | Give | Paired Give change [interval] |
| --- | --- | ---: | ---: | ---: | ---: |""")
    for row in rows:
        print(f'| {label(row)} | ' + " | ".join(arms(row, a, "managed_bytes", 4) for a in ARMS)
              + ' | ' + interval(row["builds"]["give"]["bytes"], lambda v: f"{v:+.6f}") + ' |')
    print(f"""
## Identity and limits

All 432 fresh serial launches and 6,912 measured batches are retained. Both builds passed 348 total adversarial checks and 36 full trace traversals. The second CPU readings before and after each block ranged from {min(idle):.2f}% to {max(idle):.2f}% idle, median {median(idle):.2f}%. Individual clocks remain quantized. The intervals are exploratory and assume independent blocks with a shared median. There is no adjustment for multiple comparisons. These observations do not establish production latency, a binary-provider effect or the performance of a different combination of changes.

The host used Apple M4 Pro arm64, .NET 10.0.16, SDK 10.0.302, one logical processor and JIT tiering disabled. Both builds start from b100aebbecf4087dd3efb3c330590678d808e6d5. The following hashes identify the ordered unsigned overlays and artifacts.

| Build | Overlays in order | Quoting.dll | Monad.Runtime.dll |
| --- | --- | --- | --- |""")
    for label_name in BUILDS:
        p = raw["pins"]["builds"][label_name]
        print(f'| {label_name} | {" → ".join(p["overlays"])} | {p["files"]["attribution/jit/Quoting.dll"]} | '
              f'{p["files"]["attribution/jit/Monad.Runtime.dll"]} |')
    print(f"""
## Replay

~~~sh
dir=Benchmarks/ServiceVariants
python3 -B "$dir/render.py" "$dir/{path.name}" {digest} {manifest}
python3 -B "$dir/series.py" --replay "$dir/{path.name}" --sha256 {digest}
~~~

The second command also reports all ordered pairs, ranges, order groups for each arm, first traversals, CPU and allocation contrasts.""")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("file", type=Path)
    parser.add_argument("sha256")
    parser.add_argument("manifest_sha256")
    args = parser.parse_args()
    render(args.file, args.sha256, args.manifest_sha256)
