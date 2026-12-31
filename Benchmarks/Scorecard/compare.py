"""Compare repeated captures within each engine, independent of row colors."""
import argparse
import json
from pathlib import Path

from build import HERE, history, measured, require, extra, sample


def indexed(doc):
    list(measured(doc))  # also verify matched workloads and recomputed statistics
    return {(r["family"], r["case"], r["workers"], r["engine"]): r for r in doc["rows"]}


def compare(before, after):
    for key in ("host", "runtime", "parsec", "bots", "ffmpeg", "jq"):
        require(before[key] == after[key], f"Incompatible {key}")
    def protocol(doc):
        return {k: v for k, v in doc["files"].items() if k.startswith("Benchmarks/ScoreCapture/")}
    require(protocol(before) and protocol(before) == protocol(after), "Different capture protocol")
    old, new = indexed(before), indexed(after)
    require(old.keys() == new.keys(), "Different configurations")
    for key in sorted(old):
        a, b = old[key], new[key]
        for field in ("work", "input_sha256", "cuts", "cutoff"):
            require(a.get(field) == b.get(field), f"Different {field} in {key}")
        clocks = {"roi_ms", "process_ms"}
        require(clocks.intersection(a) == clocks.intersection(b), "Changed clock boundaries")
        for clock in sorted(clocks.intersection(a)):
            x, y = a[clock], b[clock]
            delta = (y["median"] / x["median"] - 1) * 100
            noisy = x["variable"] or y["variable"]
            status = "variable" if noisy else ("review" if abs(delta) > 10 + 1e-10 else "within")
            yield dict(family=key[0], case=key[1], workers=key[2], engine=key[3], clock=clock,
                       before=x["median"], after=y["median"], change_percent=delta, status=status)


def compare_suites(before, after, old_paths, new_paths):
    old = extra.load(old_paths, before["revision"], before["host"]["cpu"], sample)
    new = extra.load(new_paths, after["revision"], after["host"]["cpu"], sample)
    require(old.keys() == new.keys(), "Different additional workloads")
    for family, case in sorted(old):
        a, b = old[family, case], new[family, case]
        for key in ("reference", "workers", "work", "input_sha256", "clock", "note"):
            require(a[key] == b[key], f"Changed {key} for {family} {case}")
        for engine in ("ref", "jit", "aot"):
            x, y = sample(a[engine]), sample(b[engine])
            delta = (y["ms"] / x["ms"] - 1) * 100
            status = "variable" if x["variable"] or y["variable"] else (
                "review" if abs(delta) > 10 + 1e-10 else "within")
            yield dict(family=family, case=case, workers=a["workers"], engine=engine, clock="process_ms",
                       before=x["ms"], after=y["ms"], change_percent=delta, status=status)


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("capture", type=Path)
    cli.add_argument("--base", type=Path, default=HERE/"421ddd1.json")
    cli.add_argument("--more", action="append", type=Path)
    cli.add_argument("--base-more", action="append", type=Path)
    args = cli.parse_args()
    base, capture = (json.loads(p.read_bytes(), object_pairs_hook=history.unique) for p in (args.base, args.capture))
    values = list(compare(base, capture))
    if args.more or args.base_more:
        values.extend(compare_suites(base, capture, args.base_more or extra.DEFAULT, args.more or []))
    print(json.dumps(dict(before=base["revision"], after=capture["revision"], metrics=values), indent=2))
