"""Recompute the complete paired report and render a self-contained HTML file."""
import argparse
import gzip
from html import escape
import json
from pathlib import Path
from statistics import median

import paired as p

NAMES = dict(capacity="Shipping capacity", alpha="Alpha blending", route="Route selection",
             orient="Orientation", civil="Calendar minutes")
ENGINES = dict(jit="CIL JIT", aot="Native AOT", native="Native AOT", wasm="Wasm")
LABELS = dict(jit="JIT vs C# JIT", aot="AOT vs C# AOT", native="AOT vs C", wasm="Wasm vs C Wasm")


ARCHIVES = {
    "evidence.json.gz": "846131fd5cabf04c279063715c89699a09ff15b96bf084009a1716c587785d3b",
    "control.json.gz": "3db863f285dfa7181f4ce3d4f685d0debe06a900d699f4ddb5c3294f0f9bbad9",
    "proof.json.gz": "ac9634c016887c62a3c76b9082e71db7ebfdbf0329396d60aa9070477b62da10",
}


def pct(r):
    return "0.0%" if abs(r-1) < .0005 else f"{(r-1)*100:+.1f}%".replace("-","−")


def band(values):
    if max(values) < .9:
        return "gain"
    if min(values) > 1.1:
        return "loss"
    if min(values) >= .9 and max(values) <= 1.1:
        return "near"
    return "split"


def ratio(x):
    return f"{x:.3f}×"


def rates(r):
    return " / ".join(map(pct,r))


def table(labels, rows):
    heads = "".join(f'<th scope="col">{v}</th>' for v in labels)
    return (f'<div class="scroll"><table><thead><tr>{heads}</tr></thead>'
            f'<tbody>{"".join(rows)}</tbody></table></div>')


def same_code(domains):
    return all(all(d["old"][k] == d["new"][k] for k in
                   ("aot/Measure", "kernel/GiveNumeric.wasm", "kernel/GiveNumeric.dll"))
               for d in domains.values())


def read(path):
    data = json.loads(gzip.decompress(path.read_bytes()))
    summary = p.summarize(data)
    if path.resolve().parent == p.HERE and path.name in ARCHIVES:
        p.need(summary["evidence"] == ARCHIVES[path.name], "archive digest mismatch")
    return data, summary


def variation(entry):
    return " ~" if any(c["variable"] for c in entry["cases"]) else ""


def comparisons(raw, summary, control, proof):
    studies = [read(control), read(proof), (raw, summary)]
    p.need(same_code(studies[0][0]["pins"]["domains"]), "control changed executable code")
    for data, _ in studies[:-1]:
        for key in ("base", "protocol", "environment", "controls", "challenges", "scripts"):
            p.need(data["pins"][key] == raw["pins"][key], "different study "+key)
        for f in p.FAMILIES:
            p.need(data["pins"]["domains"][f]["old"] == raw["pins"]["domains"][f]["old"],
                   "mismatched reference "+f)
    def label(i, name):
        return f'{name}<small>{escape(studies[i][1]["candidate"][:7])}</small>'
    rows = []
    for items in zip(*(s["results"] for _, s in studies), strict=True):
        f, k = items[0]["family"], items[0]["target"]
        if k not in p.REFS:
            continue
        cells = []
        for item in items:
            p.need((item["family"],item["target"]) == (f,k), "incompatible rows")
            values = item["change"]
            cells.append(f'<td class="{band(values)}"><b>{pct(median(values))}</b>{variation(item)}'
                         f'<small>{rates(values)}</small></td>')
        rows.append(f'<tr><th scope="row">{NAMES[f]} · {ENGINES[k]}</th>{"".join(cells)}</tr>')
    table_html = table(["Time change", label(0,"Identical code"), label(1,"Proof alone"), label(2,"Combined")], rows)
    return f"""<section><h2>How much does the analysis alone buy?</h2>
<p>Each column compares a separate build with the same original compiler. The first reruns byte-identical kernels.
The second changes the proof pass while keeping the original emitters. The third adds the new code generation.
The three runs took place at different times. Their percentages cannot be added or subtracted to attribute costs.</p>
{table_html}</section>"""


def render(raw, summary, stages=""):
    entries = {(r["family"],r["target"]): r for r in summary["results"]}
    domains = raw["pins"]["domains"]
    families = []
    for f in p.FAMILIES:
        row = [f'<tr><th scope="row"><a href="#{f}">{NAMES[f]}</a></th>']
        for k in p.REFS:
            entry = entries[f,k]
            pairs = entry["change"]
            mark = variation(entry)
            row.append(f'<td class="{band(pairs)}"><b>{pct(median(pairs))}</b>{mark}'
                       f'<small>{rates(pairs)}</small></td>')
        families.append("".join(row)+"</tr>")
    effects = table(["Time change",*map(ENGINES.get,p.REFS)],families)
    summary_cells = []
    for k in p.REFS:
        pairs = [entries[f,k]["change"] for f in p.FAMILIES]
        mid = median(median(x) for x in pairs)
        gains = sum(band(x) == "gain" for x in pairs)
        losses = sum(band(x) == "loss" for x in pairs)
        summary_cells.append(f'<div>{ENGINES[k]}<b>{pct(mid)}</b><small>{gains} faster · {losses} slower</small></div>')
    scores = []
    for k in LABELS:
        records = [entries[f,k] for f in p.FAMILIES]
        limit = records[0]["limit"]
        def score(role):
            passed = sum(max(x[role]) <= limit for x in records)
            center = median(median(x[role]) for x in records)
            return f'<td>{ratio(center)}<small>{passed} / 5 met twice</small></td>'
        scores.append(f'<tr><th scope="row">{LABELS[k]}</th><td>≤ {limit:.2f}×</td>'
                      f'{score("old")}{score("new")}</tr>')
    comparison = table(["Reference","Limit","Before","After"],scores)
    detail = []
    for f in p.FAMILIES:
        old,new = (domains[f][k] for k in p.ROLES)
        rows = []
        for k in LABELS:
            r = entries[f,k]
            ref = p.original.TARGETS[k][1]
            for item in r["cases"]:
                a = item["ns"]
                mark = " ~" if item["variable"] else ""
                rows.append(f'<tr><th scope="row">{LABELS[k]} · {item["case"]}</th>'
                            f'<td>{a["old"]:.3f}</td><td>{a["new"]:.3f}</td><td>{a[ref]:.3f}</td>'
                            f'<td class="{band(item["change"])}">{rates(item["change"])}{mark}</td>'
                            f'<td>{ratio(median(item["old"]))} → {ratio(median(item["new"]))}'
                            f'<small>{ratio(item["new"][0])} / {ratio(item["new"][1])}</small></td></tr>')
        detail.append(f'<section id="{f}"><a href="#top" class="top">Overview ↑</a><h2>{NAMES[f]}</h2>'
                      f'<p>Proved checks {old["proven"]}/{old["checks"]} → {new["proven"]}/{new["checks"]}'
                      f' · Wasm bytes {old["sizes"]["wasm"]:,} → {new["sizes"]["wasm"]:,}</p>')
        detail.append(table(["Workload","Old ns","New ns","Ref ns","Time change A / B","Relative to reference"],rows))
        detail.append("</section>")
    title = "Identical-code control" if same_code(domains) else "Compiler comparison"
    if summary["candidate"].startswith("c85a7bc"):
        title = "Proof pass comparison"
    before,after=(escape(summary[k][:7]) for k in ("base","candidate"))
    host = escape(raw["pins"]["environment"]["cpu"])
    styles = (p.HERE/"style.css").read_text()
    return f"""<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Give · {title}</title><style>{styles}</style>
<body id="top"><header><div><strong>Give &nbsp; / &nbsp; Matched numeric workloads</strong>
<h1>{title}</h1>{before} → {after} &nbsp; · &nbsp; {host} &nbsp; · &nbsp; .NET 10.0.16 &nbsp; · &nbsp; One worker</div></header>
<main><div class="metrics">{"".join(summary_cells)}</div>
<p>Median time change across five families. Faster and slower counts require a change over 10% in both repeats.</p>
<div class="layout"><div><h2>Did the same work get faster?</h2>
<p>Negative means less time. Each cell shows the median change and the two repeat comparisons below it.</p>{effects}
<p class="legend"><span class="gain">Over 10% faster</span><span class="near">Within 10%</span>
<span class="loss">Over 10% slower</span><span class="split">Mixed repeats</span></p>
<p>~ Variation in at least one case or its reference. All measured cases stay in the table.</p></div>
<div><h2>How close are we to the targets?</h2>
<p>Time divided by the reference, median across five families. Lower is better. A pass requires both repeats.</p>{comparison}
<p>The North Star asks for 80% across at least five independent families. These five share a numeric interface, so this is a provisional score.</p></div></div>
{stages}
<h2>Per-query timings</h2>
<p>Four blocks of fresh processes, reversed within each repeat. Each process checked every result and fault before timing.
Three warm-ups were excluded and nine batches retained. Times are medians of process medians.
Ratios use contemporaneous pairs before aggregation. The same Native AOT times appear against two controls.
Startup and linking are excluded.</p>
{"".join(detail)}
<footer>All five serialized plans matched byte for byte. Reference code, inputs and runtime policy stayed fixed.
The C comparison also includes differences in argument passing. Wasm uses a Node crossing for each query.
Static proof and size changes cannot isolate the time saved by one optimization.
<br>Evidence SHA-256 · {summary["evidence"]}</footer></main></body></html>"""


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("file", type=Path)
    cli.add_argument("output", type=Path)
    cli.add_argument("--stages", nargs=2, type=Path, metavar=("CONTROL","PROOF"))
    args = cli.parse_args()
    raw, summary = read(args.file)
    stages = comparisons(raw, summary, *args.stages) if args.stages else ""
    page = render(raw, summary, stages)
    with args.output.open("x",encoding="utf8") as f:
        f.write(page)
    print("PASS",summary["evidence"])
    for row in summary["results"]:
        print(row["family"],row["target"],rates(row["change"]),
              ratio(median(row["old"])),"→",ratio(median(row["new"])))


if __name__ == "__main__":
    main()
