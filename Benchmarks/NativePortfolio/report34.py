"""Render the verified five-family result from the sealed archive. No launches."""
from datetime import datetime
import argparse
import json
import os

from review34 import CASES, FAMILIES, ROLES, need, p, replay, s

ARCHIVE = "2645b7ab0682a37840c9a1de61d923309170ad7208bded7b7105df83885ce3d2"
MANIFEST = "4abd6d3a711ad78ab148977fdaad57cedd0a6d4a6dd05a31629cfec356c1faf5"
HOLD = "56778819e7bd8da5ce74fcbc160692bd03bec47531cd9b4e083b2071b6243bfa"
RECEIPT = "b55b43adfc5fcc0875384f5f2b202e314dd991b912432f7809e7806e7400b156"
NAMES = dict(capacity="Capacity", alpha="Alpha", route="Route", orient="Orientation", civil="Calendar")
ROLES_DISPLAY = {"baseline": "Baseline", "candidate": "Combined", "native": "C", "cs-aot": "C# AOT"}


def render(r):
    need(not r["numericalGate"] and set(r["identicalImageWarnings"]) == {"capacity"}
         and set(r["material"]) == {"alpha", "orient"}, "decision changed")
    domains = r["domains"]
    control = domains["capacity"]["comparisons"]["candidate/baseline"]
    lines = []

    def para(text):
        lines.extend([text, ""])

    def table(headers, rows):
        def row(cells):
            need(len(cells) == len(headers), "column count")
            lines.append("| " + " | ".join(str(x) for x in cells) + " |")
        row(headers)
        row(["---"] * len(headers))
        for cells in rows:
            row(cells)
        lines.append("")

    para("# Slot 34 · Five native workloads")
    para("**Keep the baseline compiler.** The combined build improved the paired medians for Alpha "
         "and Orientation. The unchanged Capacity executable also moved enough to fail the "
         "[predeclared stability check](Protocol.md). Defer both experimental changes.")
    para(f"In Capacity the valid-case ratio was {control['valid']['median']:.5f}× "
         f"(allowed range 0.95–1.05). The mixed-case repeat maximum divided by its minimum "
         f"was {control['mixed']['spread']:.5f}× (limit 1.10). Neither comparison changed its "
         "reference vote. The reason the identical binary varied is unresolved.")
    para("Each family gets one vote per reference. All four repeats must be at most 1.25× C or "
         "1.10× C# Native AOT. The target is four of five families for each reference. "
         "These counts describe this session even though the stability check failed.")
    votes = []
    for a in ROLES[:2]:
        for b in ROLES[2:]:
            vote = r["votes"][a + "/" + b]
            names = ", ".join(NAMES[f] for f in vote["families"])
            votes.append([ROLES_DISPLAY[a], ROLES_DISPLAY[b], f"{vote['count']}/5",
                          "Yes" if vote["meetsTarget"] else "No", names])
    table(["Give build", "Reference", "Passes", "Meets target", "Passing families"], votes)

    para("## What changed")
    para("The baseline uses the stage39c kernels. The combined build uses unsigned 64-bit division "
         "for a verified positive variable divisor and a nonnegative dividend within the unsigned "
         "32-bit range. It also combines consecutive, identical power-of-two-width range checks on "
         "three to eight immutable inputs by OR-ing their unsigned offsets. All checks in the group "
         "must have the same failure. Alpha uses both changes, Orientation only the range change. "
         "The Alpha result cannot separate the two effects. The other three families use identical "
         "executables in both positions.")
    para("These are complete call paths on an Apple M4 Pro running macOS 27.2.1 arm64, .NET 10.0.16 "
         "and SDK 10.0.302. Give and C# AOT use managed rows and an output argument. The C# reference "
         "adds debug information. The Clang -O3 C reference uses contiguous rows, a returned pair, "
         "separate translation units and no link-time optimization. The retained Calendar Wasm "
         "sidecar was unused. The ratios include the different calling conventions and exclude startup.")

    para("## Paired change")
    para("Ratios divide combined time by baseline time. Lower is faster. Each repeat pairs "
         "opposite orders. The family row weights valid and mixed equally. The two first-position "
         "columns use only blocks where the named Give build ran first. Spread is maximum divided "
         "by minimum across the four repeats. A crossing means repeats fell on both sides of 1.")
    changes, reference, times, flags = [], [], [], []
    for f in FAMILIES:
        d = domains[f]
        for case in (*CASES, "family"):
            c = d["comparisons"]["candidate/baseline"][case]
            changes.append([NAMES[f], case, *(f"{x:.4f}" for x in c["repeats"]), f"{c['median']:.5f}",
                            *(f"{c['first'][a]:.4f}" for a in ROLES[:2]), f"{c['spread']:.4f}",
                            "Yes" if c["directionChange"] else ""])
            if case != "family":
                times.append([NAMES[f], case, *(f"{d['nsPerQuery'][case][role]:.4f}" for role in ROLES)])
        for a in ROLES[:2]:
            for b in ROLES[2:]:
                result = d["comparisons"][a + "/" + b]
                family = result["family"]
                reference.append([NAMES[f], ROLES_DISPLAY[a], ROLES_DISPLAY[b],
                                  *(f"{x:.4f}" for x in family["repeats"]), f"{family['median']:.5f}",
                                  *(f"{result[c]['median']:.4f}" for c in CASES), f"{family['spread']:.4f}",
                                  "Pass" if family["passed"] else "Miss"])
        for ratio, group in d["comparisons"].items():
            for c, value in group.items():
                if value["drift"] or value.get("slow") or value.get("overTwo"):
                    flags.append([NAMES[f], " / ".join(ROLES_DISPLAY[x] for x in ratio.split("/")), c,
                                  f"{value['spread']:.4f}", ", ".join(map(str, value.get("slow", []))),
                                  ", ".join(map(str, value.get("overTwo", [])))])
    repeats = ["R1", "R2", "R3", "R4", "Median"]
    table(["Family", "Case", *repeats, "Baseline first", "Combined first", "Spread", "Crossing"], changes)
    para("## Reference comparisons")
    para("Each row divides Give time by the reference time in the same block. Valid and mixed "
         "columns give case medians. Votes use unrounded family repeats.")
    table(["Family", "Give build", "Reference", *repeats, "Valid", "Mixed", "Spread", "Vote"], reference)
    para("## Steady time in nanoseconds per query")
    para("Each cell is the median of eight process medians. Dividing these summaries does not "
         "reproduce the paired results above.")
    table(["Family", "Case", *(ROLES_DISPLAY[x] for x in ROLES)], times)

    para("## Variation and checks")
    para("The table includes every comparison whose repeat spread exceeded 1.10, any combined "
         "repeat more than 10% slower than baseline, and any repeat above 2× C. The last two "
         "columns list repeat numbers. No repeats were excluded.")
    table(["Family", "Ratio", "Case", "Spread", "Slow repeats", "Above 2× C"], flags)
    para("Within a process, a coefficient of variation above 10% or a range above 25% of the "
         "median triggers a flag. The block and process positions below start at zero. "
         "Variation across separate processes can also affect ratios.")
    table(["Block", "Position", "Family", "Case", "Role", "CV", "Range / median"],
          [[v["block"], v["position"], NAMES[v["family"]], v["case"], ROLES_DISPLAY[v["role"]],
            f"{v['cv']:.2%}", f"{v['rangeRatio']:.2%}"] for v in r["flagged"]])

    stamps = r["snapshots"]
    start, end = (datetime.fromisoformat(stamps[i]["utc"]) for i in (0, -1))
    load = [v["load"][0] for v in stamps]
    batches = len(r["processes"]) * 1024 * 2048
    para(f"Eight blocks ran on {start:%Y-%m-%d} from {start:%H:%M:%S} to {end:%H:%M:%S} UTC "
         f"({(end - start).total_seconds():.3f} s across the recorded block windows). "
         f"One-minute load snapshots ranged from {min(load):.2f} to {max(load):.2f}. "
         f"Each of {len(r['processes'])} fresh processes ran three warm and nine measured batches "
         f"of 1,024 passes over 2,048 rows. Replay validates counters, results and order for "
         f"{batches * 3:,} warm and {batches * 9:,} measured queries.")
    para("Sixty separate checks compared 122,880 answers before timing. The "
         "[independent clearance](evidence34.json) records 767,907 managed calls, including "
         "invalid input shapes, all 6,144 labels per family and extra Alpha and Orientation cases. "
         "The range change increased the instruction count for early Orientation rejections "
         "from 19 to 25. Mixed time includes those failures. No individual failure path was timed.")
    para("## Offline replay")
    para("From the repository root, run the following commands to check the archive, regenerate "
         "this page and inspect the process statistics. Replay verifies the recorded clearance "
         "digest and the [pinned inputs](pins.json). It does not run the measured executables.")
    para("```sh\npython3 -B Benchmarks/NativePortfolio/report34.py\n"
         "python3 -B Benchmarks/NativePortfolio/report34.py --json\n```")
    for label, pin in (("Archive", ARCHIVE), ("Manifest", MANIFEST), ("Reservation", HOLD),
                       ("Clearance receipt", RECEIPT)):
        lines.append(f"- {label} SHA-256 `{pin}`")
    return "\n".join(lines)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--json", action="store_true", help="print the full replay with all process observations")
    args = parser.parse_args()
    if "GIVE_LAB_HOLD" in os.environ:
        s.guard()
    result = replay(p.HERE / "slot34.json.gz", ARCHIVE, MANIFEST, HOLD, RECEIPT)
    evidence = p.HERE / "evidence34.json"
    # Bind the independent results to the same receipt checked inside the archive.
    receipt = dict(schema="give.portfolio.clearance.v1", inputs=p.read(evidence)["staticInputs"],
                   plan=p.PLAN, pins=p.PINS, gates={g: True for g in p.GATES}, evidence=p.sha(evidence))
    need(p.digest(receipt) == RECEIPT, "independent evidence changed")
    print(json.dumps(result, indent=2, sort_keys=True, allow_nan=False) if args.json else render(result))


if __name__ == "__main__":
    main()
