"""Render the private, offline scorecard from verified captures. No benchmark launches."""
import argparse
import json
import math
import re
from pathlib import Path
from statistics import median, stdev, mean
import sys

HERE = Path(__file__).resolve().parent
DEFAULT_BASELINE = HERE.parent/"History/baselines/23d51f5-public.json"
sys.path.insert(0, str(HERE.parent / "History"))
import history
import extra

require = history.require


def sample(values):
    require(len(values) >= 3 and all(type(x) in (float, int) and math.isfinite(x) and x > 0 for x in values),
            "Expected at least three positive clock samples")
    mid = median(values)
    return dict(ms=mid, samples=values, variable=stdev(values) / mean(values) > .1 or
                max(values) - min(values) > .25 * mid)


def row(family, case, clock, workers, ref, source, note, reference, jit, aot=None):
    return dict(family=family, case=case, clock=clock, workers=workers, reference=ref, source=source,
                note=note, ref=sample(reference), jit=sample(jit), aot=sample(aot) if aot is not None else None)


def survey(doc, families):
    ms = history.validate(doc)
    revision = doc["source_revision"][:7]
    for key, m in ms.items():
        f, case, _, w, b, unit = key.split("/")
        if f not in families or unit != "ms":
            continue
        def group(variants, omit=()):
            metrics = [ms["/".join((f, case, v, w, b, unit))] for v in variants]
            require(len({r["input_sha256"] for r in metrics}) == 1, "Input mismatch")
            def work(r):
                return {k: v for k, v in r["work"].items() if k not in omit}
            require(all(work(r) == work(m) for r in metrics), f"Work mismatch {key}")
            return [r["samples"] for r in metrics]

        if f in ("parsec", "parsec-scan") and m["variant"] == "native" and b in ("roi-wall", "process"):
            label = {"simdev": "simdev", "mixed": "Mixed 8 MiB", "aligned": "Aligned"}[case.split("-")[0]]
            for mode in (("cooperative", "window") if f == "parsec" else ("indexed", "partitioned")):
                values = group(["native", "cil-" + mode, "aot-" + mode], ("runtime", "budget", "window"))
                require(ms[f"{f}/{case}/cil-{mode}/{w}/{b}/ms"]["work"]["runtime"] ==
                        ms[f"{f}/{case}/aot-{mode}/{w}/{b}/ms"]["work"]["runtime"], "Runtime mismatch")
                cuts = "serial" if w == "1" else "pthreads"
                require(m["work"]["cuts"] == cuts, "Cut mismatch")
                yield row("PARSEC", label + " · " + mode, "Encoder" if b == "roi-wall" else "Process",
                          int(w), "Native C", revision,
                          f"{cuts} cuts, {m['work']['chunks']:,} chunks, {m['work']['literals']:,} literals. "
                          "Same archive and decisions. Preloaded input through output close for encoder time. "
                          "Eight pipeline threads versus up to eight Give workers on parallel rows.", *values)
        if f == "uts-ref" and m["variant"] == "native":
            yield row("UTS", "Tree " + case, "Process", 1, "Native C", revision,
                      "One worker. Give controls branching. The managed host owns DFS and SHA-1.",
                      *group(["native", "MonadCil-1"]))
        if f == "native" and case == "dense" and m["variant"] == "cpp":
            yield row("Dense", "65,536 records", "Process", 1, "C++", revision,
                      "130-slot plan. Includes launch, input and JIT.", *group(["cpp", "cil"]))
        if f == "fclones-cli" and m["variant"] == "B-sha256":
            yield row("fclones", "Small · SHA-256 groups", "Process", int(w), "Rust", revision,
                      "Same duplicate groups. Different hashing providers and output formats.",
                      *group(["B-sha256", "cil-groups"]))
        if f == "deployment" and m["variant"] == "jit-direct":
            yield row("Pair", f"{int(case):,} rounds", "Warm pair", 1, "C# direct", revision,
                      "Warm repeated pairs. Baseline is direct C# under JIT. The Give export invokes a C# loop.",
                      *group(["jit-direct", "jit-export", "aot-export"]))


def measured(doc):
    require(doc["schema"] == "give.score.v1" and re.fullmatch("[0-9a-f]{40}", doc["revision"]),
            "Unknown capture")
    for pin in [doc["archive_sha256"], *doc["files"].values()]:
        history.digest(pin)
    source = doc["revision"][:7]
    cells = {}
    for r in doc["rows"]:
        family = r["family"]
        key = (family, r["case"], r["workers"], r["engine"])
        history.digest(r["input_sha256"])
        require(key not in cells, "Duplicate benchmark cell")
        cells[key] = r
        for clock in (["process_ms", "roi_ms"] if family in ("queens", "parsec") else ["process_ms"]):
            m = r[clock]
            xs = m["samples"]
            s = sample(xs)
            require(m["n"] == len(xs) == 9 and s["ms"] == m["median"] and
                    min(xs) == m["min"] and max(xs) == m["max"] and
                    math.isclose(stdev(xs) / mean(xs), m["cv"]) and m["variable"] is s["variable"],
                    "Bad clock statistics")
        if "roi_ms" in r:
            require(all(a <= b for a, b in zip(r["roi_ms"]["samples"], r["process_ms"]["samples"])),
                    "Region exceeds process")

    def group(family, case, w, reference, engines, title, label, notes, region=None):
        keys = [(family, case, w, e) for e in engines]
        require(all(k in cells for k in keys), "Incomplete comparison")
        selected = [cells[k] for k in keys]
        ref = selected[0]
        work = ref["work"]
        require(all(r["input_sha256"] == ref["input_sha256"] and r["work"] == work for r in selected),
                "Work or input mismatch")
        if family == "parsec":
            cuts = "serial" if w == 1 else "pthreads"
            require(all(r["cuts"] == cuts == work["cuts"] for r in selected) and
                    work["input_sha256"] == ref["input_sha256"], "Cut mismatch")
            notes = (f"{cuts} cuts, {work['chunks']:,} chunks and {work['literals']:,} literals. "
                     "Same archive and decisions. Encoder includes output open through close after preload. "
                     "Parallel rows use eight pipeline threads versus up to eight Give workers.")
        if family == "queens":
            require(work["solutions"] == {"N12": 14200, "N10": 724}[case] and
                    all(r["cutoff"] == 3 for r in selected[1:]), "Wrong search work")
            notes = (f"{work['solutions']:,} solutions. Give uses a generated traversal with a depth-three "
                     "frontier. BOTS partitions the search differently.")
        for clock in ([region, "Process"] if region else ["Process"]):
            key = "process_ms" if clock == "Process" else "roi_ms"
            yield row(title, label, clock, w, reference, source, notes,
                      *(r[key]["samples"] for r in selected))

    for case, name in [("simdev", "simdev"), ("mixed", "Mixed 8 MiB")]:
        for mode in ("cooperative", "window"):
            for w in (8, 1):
                yield from group("parsec", case, w, "Native C", ["native", "cil-"+mode, "aot-"+mode],
                                 "PARSEC", name+" · "+mode, "", "Encoder")
    for n in ("12", "10"):
        for w in (2, 1):
            yield from group("queens", "N"+n, w, "BOTS OpenMP" if w == 2 else "BOTS serial",
                             ["bots-omp" if w == 2 else "bots-serial", "jit", "aot"],
                             "N-Queens", "N = "+n, "", "Search")
    yield from group("frames", "gray8", 1, "FFmpeg", ["ffmpeg", "jit", "aot"], "FFmpeg",
                     "Black frames · gray8", "64 raw 160 × 90 frames, 42 matching index and percentage pairs. "
                     "Includes launch and output. Give uses a specialized segment plan. No video decoding.")
    for mode in ("full", "take10"):
        yield from group("jq", mode, 1, "jq", ["jq", "jit", "aot"], "jq",
                         "Full reduction" if mode == "full" else "First 10 matches",
                         "262,144 integer lines, 90% target. Same sum. Give uses a specialized Int32 decoder "
                         "and reads the entire file even when the first 11 records suffice. jq parses JSON.")


def render(doc, base, suites=()):
    host = doc["host"]
    require(host["cpu"] == base["host"]["cpu"], "Different processor models")
    current = []
    additional = extra.load(suites, doc["revision"], host["cpu"], sample)
    for family, (title, label, cases) in extra.LABELS.items():
        for case, description in cases.items():
            if (family, case) not in additional:
                continue
            r = additional[family, case]
            current.append(dict(row(title, label+" · "+description, r["clock"], r["workers"],
                                    r["reference"], doc["revision"][:7], r["note"],
                                    r["ref"], r["jit"], r["aot"]), added=True, work=r["work"]))
    current.extend(measured(doc))
    archive = list(survey(base, {"parsec-scan", "uts-ref", "deployment", "native", "fclones-cli"}))
    for r in archive:
        r["archived"] = True
    data = json.dumps(dict(cpu=host["cpu"], runtime=doc["runtime"], revision=doc["revision"][:7],
                           rows=current+archive), allow_nan=False).replace("<", r"\u003c")
    return (HERE/"page.html").read_text(encoding="utf-8").replace("__DATA__", data)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", type=Path, default=DEFAULT_BASELINE)
    parser.add_argument("--score", type=Path)
    parser.add_argument("--more", type=Path, action="append", help="Add a matched give.more.v1 file")
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    doc = json.loads((args.score or HERE/"8e79f30.json").read_bytes(), object_pairs_hook=history.unique)
    suites = args.more or ([] if args.score else extra.DEFAULT)
    page = render(doc, history.read(args.baseline), suites)
    with args.output.open("x", encoding="utf-8") as out:
        out.write(page)
    print(args.output)


if __name__ == "__main__":
    main()
