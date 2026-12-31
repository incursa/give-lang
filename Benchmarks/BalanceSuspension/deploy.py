"""Slot 30. Private publication only. No deployment is started here."""
import gzip
import json
import os
from pathlib import Path
import shutil
import sys
from types import SimpleNamespace

import plan
from plan import HERE, prior, encode, sha, require, digest
from preflight import guard, write

sys.path.insert(0, str(HERE.parent / "ServiceJoinRun"))
import build

SIDES = {"base36": "src", "async03": "trial"}
RUNTIME = {"base36": "c935db77185d7ef15a3594dff70bd9243627f47b45e6b2db8f915555fb0134d8",
           "async03": "bf79f784866a05dfdc431902c816b4fb74d113ca835643a4f91fc9dc59b49830"}
INSPECTION = "5c514f028987861a238c6f52b06a614de2c61503dee044488438d91296091e8e"
ORDER = "f8e272246d18243cdde9fa98b87818540c9ad3d672e2a1f98589db789825488b"
FIXED = ("Direct.cs", "ControlTrace.cs", "Counters.cs", "ids.bin")


def previous():
    archive = HERE.parent / "ServiceJoinRun/slot25.json.gz"
    require(digest(archive) == plan.ARCHIVE, "Slot 25")
    return json.loads(gzip.decompress(archive.read_bytes()))["manifest"]


def rules(root, side):
    return root / SIDES[side] / "tmp/prod27"


def verify(root):
    require(prior.ROOT == root / "src", "private source")
    plan.verify_sources(root / "trial", root / "async03.patch")
    require(plan.prepare()["order"] == ORDER, "schedule")
    require({p.name: digest(p) for p in (root / "feed").glob("*.nupkg")} ==
            json.loads((HERE.parent / "ScoreCapture/packages.json").read_bytes()), "feed")
    for side in SIDES:
        path = rules(root, side)
        require(digest(path / "flows/Monad.Runtime.dll") == RUNTIME[side], side)
        require(digest(path / "flows/MatchedFlows.dll") == prior.FLOW, "service")
        require(digest(path / "flows.json") == INSPECTION, "inspection")
        info = json.loads((path / "flows.json").read_bytes())
        cil, = [x["cil"] for x in info["exports"] if x["name"] == "Balance"]
        require((cil["strategy"], cil["reason"], cil["async"]["callbackSites"], cil["async"]["joinSites"])
                == ("async-independent", "independent-int-pair", 2, 1), "lowering")


def prepare(out):
    old = prior.original(HERE.parent / "ServiceIntegrated/slot23-ordinary.json.gz")
    guard()
    out.mkdir()
    guard()
    (out / "temp").mkdir()
    prior.inputs(out, old)
    guard()
    (out / "schedule.json").rename(out / "prior-schedule.json")
    write(out / "schedule.json", encode(plan.project()))
    source = (HERE.parent / "ServiceLatency/Program.cs").read_text()
    shared = source[source.index("record struct Work"):source.index("    private delegate Task<int> Triple")]
    counters = source[source.index("    // Darwin arm64"):]
    end = "Console.WriteLine(string.Join(',', empty));"
    require(counters.count(end) == 1, "empty diagnostic")
    counters = counters.replace(end, end + "\n        PendingDiagnostic(expected);")
    write(out / "Counters.cs", ("using System.Diagnostics;\nusing System.Runtime.InteropServices;\n"
                                + shared + counters).encode())
    pins = previous()["admission"]["files"]["input"]
    require(all(digest(out / k) == pins[k] for k in FIXED), "legacy controls")
    require(digest(out / "schedule.json") == ORDER, "order")


def main():
    guard()
    root = prior.ROOT.parent
    verify(root)
    out = root / "locked"
    prepare(out)
    args = SimpleNamespace(out=out, feed=root / "feed")
    # Avoid differing absolute PDB paths in the two managed linker inputs.
    os.environ.update(DebugType="none", DebugSymbols="false")
    build.deploy(args, "base36", "jit", rules(root, "base36"))
    guard()
    shutil.copytree(out / "base36/jit", out / "async03/jit")
    guard()
    shutil.copyfile(rules(root, "async03") / "flows/Monad.Runtime.dll", out / "async03/jit/Monad.Runtime.dll")
    for side in SIDES:
        guard()
        build.deploy(args, side, "aot", rules(root, side))


if __name__ == "__main__":
    main()
