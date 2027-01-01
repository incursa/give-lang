"""Build a standalone North Star comparison from the audited numeric campaign."""
import argparse
import gzip
from html import escape
import json
from pathlib import Path
import sys
from statistics import median

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "Matched"))
import report

NAMES = dict(capacity="Shipping capacity", alpha="Alpha blending", route="Route selection",
             orient="Orientation", civil="Calendar minutes")
ENGINES = {"jit": "CIL JIT", "cs-jit": "C# JIT", "aot": "Native AOT", "cs-aot": "C# AOT",
           "native": "Native C", "wasm": "Give Wasm", "c-wasm": "C Wasm"}
LABELS = {"jit": ".NET JIT", "aot": ".NET AOT", "native": "Native", "wasm": "WebAssembly"}


def table(columns, rows):
    head = "".join(f"<th scope=col>{s}</th>" for s in columns)
    return (f'<div class="scroll"><table><thead><tr>{head}</tr></thead>'
            f'<tbody>{"".join(rows)}</tbody></table></div>')


def ratio(x):
    return f"{x:.3f}×"


def cell(v):
    short = {"jit": "JIT vs C#", "aot": "AOT vs C#", "native": "AOT vs C", "wasm": "Wasm vs C"}
    key = v["target"]
    label = f'{short[key]} · {report.TARGETS[key][2]:.2f}×'
    start = f'<td data-label="{label}"'

    if not v["validated"]:
        return start + ' class="none">' + escape(", ".join(v["excluded"])) + "</td>"
    status = "Split" if v["disagreement"] else "Met" if v["passed"] else "Miss"
    mark = " ~" if v["variable"] else ""
    return (f'{start} class="{status}"><b>{ratio(v["ratio"])}</b> {status}{mark}'
            f'<small>{ratio(v["runs"]["A"]["ratio"])} / {ratio(v["runs"]["B"]["ratio"])}</small></td>')


def matrix(data):
    votes = {(v["family"], v["target"]): v for v in data["families"]}
    columns = ["Workload"]
    for key, (_, ref, limit) in report.TARGETS.items():
        columns.append(f'{LABELS[key]}<small>vs {ENGINES[ref]} · ≤ {limit:.2f}×</small>')
    rows = []
    for f in report.FAMILIES:
        title = escape(NAMES[f])
        if votes[f, "jit"]["validated"]:
            title = f'<a href="#{f}">{title}</a>'
        cells = "".join(cell(votes[f, k]) for k in report.TARGETS)
        rows.append(f'<tr><th scope=row>{title}</th>{cells}</tr>')
    totals, medians = [], []
    for k in report.TARGETS:
        eligible = [votes[f, k] for f in report.FAMILIES if votes[f, k]["validated"]]
        twice = sum(all(r["passed"] for r in v["runs"].values()) for v in eligible)
        misses = sum(not any(r["passed"] for r in v["runs"].values()) for v in eligible)
        mid = ratio(median(v["ratio"] for v in eligible)) if len(eligible) == len(report.FAMILIES) else "—"
        medians.append(f'<td data-label="{LABELS[k]}"><b>{mid}</b></td>')
        totals.append(f'<td data-label="{LABELS[k]}"><b>{twice} of {len(report.FAMILIES)}</b>'
                      f'<small>{misses} miss · {len(eligible)-twice-misses} split · '
                      f'{len(report.FAMILIES)-len(eligible)} missing</small></td>')
    rows.append('<tr><th scope=row>Median of five</th>' + "".join(medians) + "</tr>")
    rows.append('<tr><th scope=row>Met in both runs</th>' + "".join(totals) + "</tr>")
    return table(columns, rows)


def samples(run, key):
    values = " · ".join(f"{v:.4f}" for v in run[key+"_ns"])
    return (f'<details><summary>{run[key+"_stats"]["median"]:.3f}</summary>'
            f'<div class="samples">{values}</div></details>')


def details(data, family):
    rows = []
    for item in data["rows"]:
        if item["family"] != family:
            continue
        label = ENGINES[item["give"]] + " / " + ENGINES[item["reference"]]
        for rep in report.REPEATS:
            run = item["runs"][rep]
            mark = " ~" if run["variable"] else ""
            attention = " · Investigate" if item["investigate"] else ""
            rows.append(f'<tr><th scope=row>{label}</th><td>{item["case"]} · {rep}</td>'
                        f'<td>{samples(run,"give")}</td><td>{samples(run,"ref")}</td>'
                        f'<td>{ratio(run["ratio"])}{mark}{attention}</td></tr>')
    if not rows:
        return ""
    faults = next(row["work"]["failures"] for row in data["rows"]
                  if row["family"] == family and row["case"] == "mixed")
    proof = next(row for row in data["controls"] if row["family"] == family)
    stats = table(["Deployment pair", "Case · run", "Give ns", "Reference ns", "Ratio"], rows)
    clocks = [f'<tr><th scope=row>{ENGINES[p["engine"]]}</th><td>{p["ms"]["A"]:.2f}</td>'
              f'<td>{p["ms"]["B"]:.2f}</td></tr>' for p in data["process"]
              if p["family"] == family and p["engine"] in ENGINES]
    return (f'<section id="{family}"><a class="back" href="#top">Overview ↑</a><h2>{NAMES[family]}</h2>'
            f'<p>{faults} expected failures per 2,048 mixed inputs. '
            f'The scalar model proved {proof["proven"]} of {proof["checks"]} recorded checks.</p>'
            f'{stats}<details class="startup"><summary>Fresh single-query processes · ms</summary>'
            '<p>One launch per run, including loading, parsing, output and exit. Descriptive only.</p>'
            f'{table(["Deployment","Run A","Run B"],clocks)}</details></section>')


def render(data):
    host = data["machine"]
    cases = "".join(details(data, f) for f in report.FAMILIES)
    failure = ""
    if data["failures"]:
        failure = "<h3>Failed launches</h3><pre>" + escape(json.dumps(data["failures"], indent=2)) + "</pre>"
    status = "Completed captures" if data["complete"] else "Partial capture"
    flags = [r for r in data["rows"] if r["investigate"]]
    if flags:
        names = ", ".join(dict.fromkeys(NAMES[r["family"]] for r in flags))
        failure += f'<p class="alert">{len(flags)} cases took over twice the native reference time in both runs. Review {names}.</p>'
    style = (HERE/"report.css").read_text(encoding="utf-8")
    return f"""<!doctype html><html lang="en"><meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Give · Matched numeric workloads</title><style>{style}</style>
<body id="top"><header><div><strong>Give &nbsp; / &nbsp; North Star</strong>
<h1>Matched numeric workloads</h1>
{escape(host["cpu"])} · .NET {escape(host["version"])} · Node {escape(host["node"])} · one worker · {escape(data["revision"][:7])}
</div></header><main>
<p><b>{status} · provisional.</b> All five workloads use the same scalar interface.
The broader language target needs 80% across at least five independent eligible families per category.
This experiment does not establish portfolio coverage.</p>
{matrix(data)}{failure}
<p>Each cell compares Give time with its reference. Lower is better. The bold ratio is the median across the two cases after taking the median of the two runs per case. Runs A and B appear below it. Split means the two runs disagree on passing.
The bottom row requires both to pass.</p>
<p>Native compares Give Native AOT with optimized C. The managed array and C argument conventions differ.
Wasm includes one Node crossing per query in each direction, passing 32 input bytes and returning 12 result bytes logically.
A tilde indicates a sample CV above 10%, a range above 25% of the median, or a case ratio change above 10% between runs. Startup is separate.</p>
<h2>Measurements per query</h2>
<p>Each case uses 2,048 inputs. The mixed case replaces every sixteenth input with a fault probe.
Every deployment checks results before timing. Each process excludes three warm-up batches.
Select a median for all nine measured samples in nanoseconds per query.</p>
{cases}
<footer>Source revision {escape(data["revision"])}<br>Protocol SHA-256 {escape(data["protocol_sha256"])}
<br>Evidence SHA-256 {escape(data["evidence_sha256"])}</footer></main></body></html>"""


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("output", type=Path)
    source = cli.add_mutually_exclusive_group()
    source.add_argument("--archive", type=Path, nargs="?", const=report.ARCHIVED_BUNDLE,
                        help="Recheck the original source and archived campaign")
    source.add_argument("--partial", action="store_true", help="Show only fully verified pairs from a live run")
    args = cli.parse_args()
    if args.partial:
        data = report.summarize(report.collect(partial=True), partial=True)
    elif args.archive:
        if args.archive.resolve() != report.ARCHIVED_BUNDLE.resolve():
            cli.error("Use the campaign's checked-in archive for source and evidence verification")
        data = report.archive_summary()
    else:
        data = report.summarize(json.loads(gzip.decompress(report.BUNDLE.read_bytes())))
        if data != json.loads(report.SUMMARY.read_bytes()):
            raise ValueError("Summary differs from the raw campaign")
    page = render(data)
    with args.output.open("x", encoding="utf-8") as file:
        file.write(page)
    print(len(data["rows"]), "paired cases,", len(data["pending"]), "pending captures,",
          len(data["failures"]), "failure reports")


if __name__ == "__main__":
    main()
