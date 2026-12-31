"""Slot 25 cold checks only. This tool never acquires the measurement lock."""
import argparse
import gzip
import hashlib
from itertools import permutations, product
import json
import os
from pathlib import Path
import random
import shutil
import struct
import subprocess

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
ARMS = ("direct", "matched", "give")
BUILDS = ("stage27", "join03")
CASES = ("cached", "fresh", "asset-held", "asset-held-fresh", "offset-held", "both-held")
IDS = struct.pack("<2048i", *range(1, 2049))
FLOW = "490c5db90f7336b64558e80e1ae29dfb1a0263d2dfb5708a648856c9051605a8"
RUNTIME = {"stage27": "7677e31f2b6b37cd587aae32662f6036e223e2ae1b7c5796b0abc8e09f462f61",
           "join03": "c935db77185d7ef15a3594dff70bd9243627f47b45e6b2db8f915555fb0134d8"}
HEADER = "10.0.16|True|1"


def require(condition, message):
    if not condition:
        raise ValueError(message)


def guard():
    hold = Path(os.environ["GIVE_LAB_HOLD"])
    require(hold.is_absolute() and hold.parent.is_dir() and not os.path.lexists(hold), "HOLD")


def sha(data):
    return hashlib.sha256(data).hexdigest()


def digest(path):
    return sha(path.read_bytes())


def encode(value):
    return (json.dumps(value, sort_keys=True, separators=(",", ":")) + "\n").encode()


def write(path, data):
    guard()
    with path.open("xb") as stream:
        stream.write(data)


def schedule():
    rng = random.Random(3125)
    cells = list(product(CASES, ("jit", "aot")))
    orders = list(permutations(ARMS))
    for n, order in enumerate(orders):
        block = list(product(rng.sample(cells, len(cells)), BUILDS, order))
        for flip in (0, 1):
            for cell, build, arm in block[::1 - 2 * flip]:
                yield (2 * n + 1 + flip, *cell, build, arm)


def expected(mode):
    require(mode in CASES, "case")
    left = mode in ("asset-held", "asset-held-fresh", "both-held")
    right = mode in ("offset-held", "both-held")
    releases = 2048 * (left + right)
    fresh = {"fresh": 4096, "asset-held-fresh": 2048}.get(mode, 0)
    events = []
    for number in range(1, 2049):
        a, b = number + 17, 3 * number + 11
        events.append(f"A{number}")
        if not left:
            events.append(f"a{a}")
        events.append(f"B{number}")
        if not right:
            events.append(f"b{b}")
        if left:
            events.extend(("R1", f"a{a}"))
        if right:
            events.extend(("R2", f"b{b}"))
        events.append(f"O{4 * number + 28}")
    h = 14695981039346656037
    for event in events:
        for value in (ord(event[0]), int(event[1:])):
            h = ((h ^ value) * 1099511628211) % (1 << 64)
    return [HEADER, f"2048|2048|0|{releases}|2048|{h}", ",".join(events),
            f"{4096 - fresh - releases}|{fresh}|{releases}", sha(IDS)]


def verify(actual, target, label):
    require(actual == target, f"{label} unexpected lines " +
            str([i for i, (x, y) in enumerate(zip(actual, target)) if x != y]))


def original(archive):
    require(digest(archive) == "c140cac6be89371280186f0cd851206046df67a268e42d7e9559bf002a99b712",
            "Slot 23 ordinary archive")
    manifest = json.loads(gzip.decompress(archive.read_bytes()))["manifest"]
    require(sha(encode(manifest)) == "bfa4182641572bacaf9af96daa0ca5998be96d9e28b83eba92e3ad8d058baebb",
            "Slot 23 manifest")
    controls = manifest["checks"]["ordinary"]["final"]["balance"]
    require(manifest["pins"]["shared"]["input"] == sha(IDS), "input")
    for mode, previous in (("cached", "balance-cached"), ("asset-held", "balance-held")):
        lines = expected(mode)
        for arm in ARMS:
            require(controls["traces"][f"{previous}/jit/{arm}"] ==
                    dict(result=lines[1], trace=sha(lines[2].encode())), "prior trace")
    return manifest


def inputs(out, manifest):
    reference = manifest["pins"]["ordinary"]["final"]["drivers"]["balance"]["generated"]
    driver = (HERE.parent / "MatchedMore/Driver.cs").read_text()
    method = driver[driver.index("    private static async Task<int> PairReference("):
                    driver.index("    private static byte[] LabelsReference(")]
    alias = next(line for line in driver.splitlines() if line.startswith("using Read ="))
    trace = (ROOT / "Experiments/Runtime/CallbackTrace.cs").read_text()
    files = {"Direct.cs": alias + "\nsealed partial class Job\n{\n" + method + "}\n",
             "ControlTrace.cs": "namespace Monad.Runtime;\n\n" +
             trace[trace.index("public sealed class CallbackTrace"):].replace("CallbackTrace", "ControlTrace")}
    for name, source in files.items():
        require(sha(source.encode()) == reference[name], name)
        write(out / name, source.encode())
    for name, pin in (("Checks.cs", "9e59ed7eb94e0bff5c4580120fb58e61464ce9a4e466b3e7977748ddb2b92815"),
                      ("Matched.cs", "d0e5e783e6a82371aea9bcc07aef9ad86c30f846082828b1a0c3a0dc4ebd86c8")):
        require(digest(HERE.parent / "ServiceBalance" / name) == pin, name)
    write(out / "ids.bin", IDS)
    write(out / "schedule.json", encode(list(schedule())))


def admission(build, root):
    rules = root / "flows"
    require(digest(rules / "MatchedFlows.dll") == FLOW and
            digest(rules / "Monad.Runtime.dll") == RUNTIME[build], build)
    require(digest(root / "flows.json") == "5c514f028987861a238c6f52b06a614de2c61503dee044488438d91296091e8e",
            "inspection")
    info = json.loads((root / "flows.json").read_bytes())
    cil, = [x["cil"] for x in info["exports"] if x["name"] == "Balance"]
    require((cil["strategy"], cil["reason"], cil["async"]["callbackSites"], cil["async"]["joinSites"])
            == ("async-independent", "independent-int-pair", 2, 1), "Balance lowering")


def deploy(out, feed, stage, trial):
    require({p.name: digest(p) for p in feed.glob("*.nupkg")} ==
            json.loads((HERE.parent / "ScoreCapture/packages.json").read_bytes()), "offline feed")
    guard()
    subprocess.run(["dotnet", "publish", HERE / "JoinCases.csproj", "-c", "Release", "-m:2",
                    "-nr:false", "-v:q", "--source", feed, "-p:NuGetAudit=false",
                    "-p:EnableSourceControlManagerQueries=false", "-p:UseSharedCompilation=false",
                    "--artifacts-path", out / "build", "-o", out / "stage27", f"-p:Controls={out}",
                    f"-p:Rules={stage / 'flows'}", "-r", "osx-arm64", "--self-contained", "true",
                    "-p:RuntimeFrameworkVersion=10.0.16", "-p:PublishAot=false"], check=True,
                   env=dict(os.environ, DOTNET_PROCESSOR_COUNT="2"))
    guard()
    shutil.copytree(out / "stage27", out / "join03")
    guard()
    shutil.copyfile(trial / "flows/Monad.Runtime.dll", out / "join03/Monad.Runtime.dll")
    files = {b: {str(p.relative_to(out / b)): digest(p) for p in (out / b).rglob("*") if p.is_file()}
             for b in BUILDS}
    for b in BUILDS:
        require(files[b]["MatchedFlows.dll"] == FLOW and files[b]["Monad.Runtime.dll"] == RUNTIME[b], b)
    require(files["stage27"] == {**files["join03"], "Monad.Runtime.dll": RUNTIME["stage27"]},
            "unexpected caller or dependency change")
    return files


def check_deployment(files, manifest):
    prior = manifest["pins"]["ordinary"]["final"]["drivers"]["balance"]["files"]["jit"]
    shared = {k: v for k, v in prior.items() if k not in
              ("Balance", "Balance.dll", "Balance.deps.json", "Balance.runtimeconfig.json")}
    expected_caller = {"JoinCases", "JoinCases.dll", "JoinCases.pdb", "JoinCases.deps.json",
                       "JoinCases.runtimeconfig.json"}
    require(len(shared) == 188 and files.keys() - shared.keys() == expected_caller and
            all(files.get(k) == v for k, v in shared.items()), "Slot 23 dependency drift")


def run(out, manifest):
    results = {}
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("DOTNET_", "COMPLUS_", "DYLD_"))}
    env.update(manifest["pins"]["shared"]["controls"])
    env["TMPDIR"] = str(out / "temp") + "/"
    guard()
    (out / "temp").mkdir()
    for build in BUILDS:
        def launch(*args):
            guard()
            p = subprocess.run([out / build / "JoinCases", *args], capture_output=True,
                               cwd=out, env=env, timeout=45)
            require(p.returncode == 0 and not p.stderr, (build, args, p.stderr[:500]))
            return p.stdout.decode().splitlines()

        controls = launch("controls")
        verify(controls, [HEADER] + manifest["checks"]["ordinary"]["final"]["balance"]["controls"]["jit"],
               build)
        results[build] = {"controls": controls, "cases": {}}
        for mode in CASES:
            target = expected(mode)
            for arm in ARMS:
                label = mode + "/" + arm
                lines = launch(arm, mode, out / "ids.bin")
                verify(lines, target, label)
                results[build]["cases"][label] = dict(result=lines[1], trace=sha(lines[2].encode()),
                                                      counts=lines[3], output=sha(encode(lines)))
        print("PASS", build, len(controls) - 1, "controls,", len(CASES) * len(ARMS), "traces")
    require(results["stage27"] == results["join03"], "cold parity")
    return results


def main():
    ap = argparse.ArgumentParser()
    for arg in ("archive", "feed", "stage", "trial", "out"):
        ap.add_argument("--" + arg, type=Path, required=True)
    args = ap.parse_args()
    guard()
    manifest = original(args.archive)
    stage, trial, out = args.stage.resolve(), args.trial.resolve(), args.out.resolve()
    admission("stage27", stage)
    admission("join03", trial)
    guard()
    out.mkdir()
    inputs(out, manifest)
    files = deploy(out, args.feed.resolve(), stage, trial)
    check_deployment(files["stage27"], manifest)
    results = run(out, manifest)
    write(out / "preflight.json", encode(dict(archive=digest(args.archive), input=sha(IDS),
          schedule=digest(out / "schedule.json"), files=files, checks=results)))
    print("JIT preflight", digest(out / "preflight.json"), "schedule", digest(out / "schedule.json"))


if __name__ == "__main__":
    main()
