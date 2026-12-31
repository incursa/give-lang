"""Archive one or two verified campaigns into a new directory, including CIL decisions."""
import argparse
import json
from pathlib import Path
import subprocess
import tempfile

from capture import HERE, OUT, model, pins, run
import results


def inspect(archive, raw):
    source = run.origin(archive)
    work = OUT / source["revision"][:7]
    compiler = work / "build/bin/Library/release/Monad.Library.dll"
    project = HERE / "Flows.msproj.json"
    run.require(source == raw["pins"]["source"], "archive mismatch")
    api = work / "Flows/lib/api.json"
    with tempfile.TemporaryDirectory(dir=work / "temp") as folder:
        subprocess.run(["dotnet", compiler, "build", project, folder], cwd=run.ROOT, check=True,
                       stdout=subprocess.DEVNULL)
        for name in ("api.json", "MatchedFlows.dll", "Monad.Runtime.dll"):
            run.require(run.digest(Path(folder) / name) == raw["pins"]["binaries"]["Flows/lib/" + name],
                        "re-emission drift " + name)
    inspection = subprocess.check_output(["dotnet", compiler, "inspect", project], cwd=run.ROOT)
    decisions = json.loads(inspection)
    run.require(decisions["sources"][0]["sha256"] == raw["pins"]["harness"]["Flows.msf"], "source pin")
    return api.read_bytes(), inspection


def main():
    cli = argparse.ArgumentParser()
    cli.add_argument("output", type=Path)
    cli.add_argument("archives", nargs="+", type=Path)
    args = cli.parse_args()
    run.require(len(args.archives) in (1, 2), "one revision or a pair")
    inputs = {c: model.oracle(c) for c in model.cases()}
    data, hashes, campaigns = {}, {}, []
    for archive in args.archives:
        key = run.origin(archive)["revision"][:7]
        work = OUT / key
        bundle = work / "evidence.json.gz"
        raw = results.read_bundle(bundle)
        run.require(raw["pins"] == pins(archive, work, inputs), "changed pins")
        results.summarize(raw, inputs)
        campaigns.append(raw)
        api, decision = inspect(archive, raw)
        data[key + ".json.gz"] = bundle.read_bytes()
        data[key + ".api.json"] = api
        data[key + ".inspect.json"] = decision
        hashes[key] = {"bundle": run.sha(data[key + ".json.gz"]), "inspection": run.sha(decision)}
    if len(campaigns) == 2:
        results.compare(*campaigns, inputs)
    args.output.mkdir(parents=True)
    for filename, content in data.items():
        (args.output / filename).write_bytes(content)
    (args.output / "sha256.json").write_text(json.dumps(hashes, indent=2) + "\n")


if __name__ == "__main__":
    main()
