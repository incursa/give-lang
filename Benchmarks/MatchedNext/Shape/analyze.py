"""Check service method metadata against captured binaries and solve an allocation mixture model."""
import argparse
import gzip
import json
from pathlib import Path
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "Service"))
import results
import run

EXPECTED = {"82371e0": "6e9f837fcc1feaf43a31b583979d98cf941b0d6033fa18e422ae0cb75105894c",
            "324ab82": "ea90b2496089ba6027dda81803b6852f7580aa548ac6363fdcacd4dfc7f313da"}


def model(rows, runtime, arm):
    observations = []
    for row in rows:
        if row["deployment"] != runtime:
            continue
        work = row["work"]
        share = work["commits"] / work["requests"]
        bounds = {r[arm][field] for r in row["repeats"].values() for field in ("min_bytes", "max_bytes")}
        run.require(len(bounds) == 1, "allocation varied across measured batches")
        observations.append((share, bounds.pop()))
    (lo, rare), (hi, dense) = sorted(observations)
    run.require(lo == 1/16 and hi == 15/16, "unexpected approval rates")
    difference = (dense - rare) / (hi - lo)
    denied = rare - lo * difference
    return dict(rare=rare, dense=dense, estimated_denied=denied, estimated_approved=denied + difference)


def analyze(folder=None):
    old, new = results.archived()
    left, right, _ = results.compare(old, new)
    api = HERE / "evidence/api.json"
    plan = run.load(api)["exports"][0]
    run.require(plan["roots"] == [9, 2, 7] and len(plan["graph"]["nodes"]) == 9, "unexpected plan")
    entries = []
    for raw in (old, new):
        pins = raw["pins"]
        key = pins["source"]["revision"][:7]
        data = ((folder / (key + ".json")).read_bytes() if folder else
                gzip.decompress((HERE / "evidence" / (key + ".json.gz")).read_bytes()))
        if not folder:
            run.require(run.sha(data) == EXPECTED[key], "changed method evidence")
        shape = json.loads(data)
        run.require(run.digest(api) == pins["binaries"]["Quote/lib/api.json"], "plan pin")
        for module in ("Driver", "Quoting", "Monad.Runtime"):
            run.require(shape["pins"][module] == pins["binaries"][f"Quote/jit/{module}.dll"], "module drift")
        entries.append(shape["entries"])
    run.require(entries[0] == entries[1], "changed method shapes")
    selected = {k: item for k, item in entries[0].items()
                if k.startswith(("Job", "Quoting", "Monad.Runtime.AsyncFrame+Invocation::",
                                 "Monad.Runtime.AsyncFrame+Invocation+<Result>", "Monad.Runtime.AsyncFrame::Invoke"))}
    allocations = {}
    for runtime in run.RUNTIMES:
        for arm in run.ARMS:
            estimate = model(left["rows"], runtime, arm)
            run.require(estimate == model(right["rows"], runtime, arm), "changed allocation model")
            allocations[runtime + "/" + arm] = estimate
    return dict(schema="give.matched.service.shape.v1", eligible=False,
                assumption="constant bytes per approved or denied request, with no per-batch intercept",
                bytes_per_request=allocations, roots=plan["roots"], methods=selected)


if __name__ == "__main__":
    cli = argparse.ArgumentParser()
    cli.add_argument("--fresh", type=Path)
    print(json.dumps(analyze(cli.parse_args().fresh), indent=2))
