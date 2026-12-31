"""Pin, measure or replay only the historical service cases, without a parent stream build."""
import argparse
import gzip
from pathlib import Path
import platform
from statistics import median
import subprocess
import sys

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(HERE.parent / "MatchedNext/Service"))
import results
import service
import report
import run
from run import require


def inputs():
    return {case: service.oracle(case) for case in service.cases()}


def host():
    def info(*cmd):
        return subprocess.check_output(cmd, text=True).strip()
    return dict(cpu=info("sysctl", "-n", "machdep.cpu.brand_string"), arch=platform.machine(),
                os=info("sw_vers", "-productVersion"), build=info("sw_vers", "-buildVersion"),
                sdk=info("dotnet", "--version"), runtime="10.0.16")


def identity(out, archive):
    cases = inputs()
    for case in cases:
        require(run.digest(out / "inputs" / case.file) == case.sha, "input drift")
    files = {str(p.relative_to(out)): run.digest(p) for p in sorted((out / "Quote").glob("*/*"))
             if p.is_file() and p.suffix != ".pdb"}
    api = run.load(out / "Quote/lib/api.json")
    for name, prop in (("Quoting", "assemblySha256"), ("Monad.Runtime", "runtimeSha256")):
        require(files[f"Quote/lib/{name}.dll"] == api[prop].lower() == files[f"Quote/jit/{name}.dll"],
                "runtime or executable drift")
    require(all(files["Quote/" + r + "/Driver"] for r in run.RUNTIMES), "incomplete build")
    require((out / "Job.cs").read_bytes().endswith(
        b"record struct Work" + (service.HERE / "Driver.cs").read_bytes().split(b"record struct Work", 1)[1]),
        "job drift")
    closure = sorted((out / "build/bin/Library/release").glob("*.dll"))
    require(any(p.name == "Monad.Library.dll" for p in closure), "missing frontend")
    inspect = run.load(out / "Quote/inspect.json")
    route, = inspect["exports"]
    return dict(source=run.origin(archive), host=host(), controls=run.CONTROLS, harness=service.harness(),
                fixtures=service.fixtures(cases), binaries=files, route=route["cil"],
                inspection=run.digest(out / "Quote/inspect.json"),
                compiler={p.name: run.digest(p) for p in closure},
                followup={p: run.digest(HERE / p) for p in
                          ("Protocol.md", "capture.py", "build.sh", "controls.sh", "Controls.cs", "Controls.csproj", "check.py")})


def match(pins, prior):
    for key in ("host", "controls", "fixtures", "harness"):
        require(pins[key] == prior["pins"][key], "historical drift in " + key)


def present(raw):
    summary = results.summarize(raw, inputs())
    print(summary["source"]["revision"], "uncompressed evidence", summary["evidence_sha256"])
    for row in summary["rows"]:
        a, b = row["repeats"].values()
        print(row["case"], row["deployment"], "A/B/center", *(round(n, 3) for n in
              (a["ratio"], b["ratio"], row["ratio"])), "shift", row["shift"],
              "split", row["disagreement"], "variable", row["variable"])
        for arm in run.ARMS:
            print(arm, "ns min/median/max, bytes", [[round(r[arm][k], 3) for k in
                  ("min_ns", "ns_per_request", "max_ns", "allocated_bytes_per_request")] for r in (a, b)])
    print("two-case median by runtime", {rt: median(row["ratio"] for row in summary["rows"]
                                                     if row["deployment"] == rt) for rt in run.RUNTIMES})
    return summary


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["pin", "measure", "verify"])
    parser.add_argument("path", type=Path, help="output directory for pin/measure, evidence.json.gz for verify")
    parser.add_argument("--archive", type=Path)
    parser.add_argument("--against", type=Path, help="optional baseline evidence.json.gz")
    args = parser.parse_args()
    prior = report.read_bundle(args.against) if args.against else results.archived()[-1]
    out = args.path.resolve()
    if args.action == "verify":
        raw = report.read_bundle(out)
        match(raw["pins"], prior)
        present(raw)
        _, _, delta = results.compare(prior, raw)
        for row in delta["rows"]:
            print(row["case"], row["deployment"], "arm change %",
                  {k: round((v-1)*100, 1) for k, v in row["after_over_before"].items()})
        return
    require(args.archive is not None, "give --archive SOURCE.tar")
    fixed = identity(out, args.archive)
    match(fixed, prior)
    if args.action == "pin":
        run.write(out / "pins.json", fixed)
        print("PASS pins", fixed["source"], fixed["route"]["strategy"], fixed["route"]["reason"])
        return
    require(run.load(out / "pins.json") == fixed, "changed since pin")
    cases = inputs()
    raw = dict(pins=fixed)
    for phase in ("check", "A", "B"):
        run.collect(out, phase, cases)
        raw[phase] = run.read_rows(out, phase)
        run.validate(raw[phase], phase, cases)
    require(fixed == identity(out, args.archive), "changed during run")
    summary = present(raw)
    with (out / "evidence.json.gz").open("xb") as stream:
        stream.write(gzip.compress(run.encode(raw), mtime=0))
    run.write(out / "summary.json", summary)
    require(report.read_bundle(out / "evidence.json.gz") == raw, "replay mismatch")


if __name__ == "__main__":
    main()
