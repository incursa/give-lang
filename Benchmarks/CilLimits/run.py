"""Warm direct-call controls for the legacy wrapping integer library profile."""
import argparse
from datetime import datetime, timezone
import fcntl
import gzip
from hashlib import sha256
import json
import os
from pathlib import Path
import platform
import re
import shutil
import statistics
import subprocess
import tempfile

from fixture import cases, DATA, expected as expected_digests, generate, PAIRS

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
LAB = ROOT / "tmp/give-preview"
BASE = "82371e06f5bf3cbec84e5749ab8cd8cee6db2c8d"
CLI = Path("Experiments/Library/bin/Release/net10.0/Monad.Library.dll")
CASES = [*cases(), "Count8", "Detect"]
ROUNDS = 6
BATCHES = 20
ENV = os.environ | dict(DOTNET_TieredCompilation="0", DOTNET_PROCESSOR_COUNT="1",
                        DOTNET_NOLOGO="true", DOTNET_CLI_TELEMETRY_OPTOUT="1",
                        MSBUILDDISABLENODEREUSE="1", NuGetAudit="false")
BUILD = ["-c", "Release", "-m:2", "-nr:false", "-v:q", "-p:UseSharedCompilation=false"]


def require(valid, message):
    if not valid:
        raise ValueError(message)


def digest(path):
    return sha256(path.read_bytes()).hexdigest()


def invoke(*args, cwd=ROOT):
    return subprocess.check_output(args, cwd=cwd, env=ENV, timeout=300)


def compile_library(work, arm, cli):
    folder = work / arm
    folder.mkdir(exist_ok=True)
    project = work / "Limits.msproj.json"
    (folder / "plan.json").write_bytes(invoke("dotnet", cli, "plan", project))
    (folder / "inspect.json").write_bytes(invoke("dotnet", cli, "inspect", project))
    invoke("dotnet", cli, "build", project, folder / "lib")
    plan = json.loads((folder / "plan.json").read_bytes())
    inspect = json.loads((folder / "inspect.json").read_bytes())
    require(plan == inspect["document"], "Changed execution plan during inspection")
    discovery = HERE.parent / "Discovery/BlackFrame.msproj.json"
    real = json.loads(invoke("dotnet", cli, "plan", discovery))
    require(plan["exports"][-2:] == real["exports"], "Discovery plans changed in the combined fixture")
    api = json.loads((folder / "lib/api.json").read_bytes())
    assembly = digest(folder / "lib/Limits.dll")
    runtime = digest(folder / "lib/Monad.Runtime.dll")
    require(api.pop("assemblySha256").lower() == assembly and api["runtimeSha256"].lower() == runtime,
            "Published manifest does not match DLLs")
    return dict(assembly=assembly, runtime=runtime, plan=digest(folder / "plan.json"),
                api=sha256(json.dumps(api, sort_keys=True).encode()).hexdigest(),
                cpu={e["name"]: e["cpu"] for e in inspect["exports"]},
                cil={e["name"]: e.get("cil") for e in inspect["exports"]})


def build_probe(work, arm, native=False, publish=False):
    folder = work / arm
    mode = "aot" if native else "jit"
    output = folder / mode
    options = ["-p:LibraryDir=" + str(folder / "lib"), "--artifacts-path", folder / ("obj-" + mode),
               "-o", output, *BUILD]
    if ENV.get("GIVE_NUGET_SOURCE"):
        options.extend(["--source", ENV["GIVE_NUGET_SOURCE"]])
    if publish or native:
        rid = invoke("dotnet", "msbuild", HERE / "Probe.csproj", "-nologo",
                     "-getProperty:NETCoreSdkRuntimeIdentifier").decode().strip()
        options.extend(["-p:PublishAot=" + str(native).lower(), "-r", rid, "--self-contained", "true"])
        if ENV.get("GIVE_RUNTIME_VERSION"):
            options.append("-p:RuntimeFrameworkVersion=" + ENV["GIVE_RUNTIME_VERSION"])
    log = folder / ("build-" + mode + ".log")
    with log.open("wb") as stream:
        subprocess.run(["dotnet", "publish" if publish or native else "build", HERE / "Probe.csproj", *options],
                       cwd=ROOT, env=ENV, stdout=stream, stderr=subprocess.STDOUT, check=True, timeout=300)
    return digest(output / ("Probe" if native else "Probe.dll"))


def sample(work, engine, arm, blocks):
    output = work / arm / engine
    command = [output / "Probe"] if blocks else ["dotnet", output / "Probe.dll"]
    lines = invoke(*command, work / "records.bin", str(blocks)).decode().splitlines()
    parsed = dict(engine=engine, arm=arm, checked={}, shape={}, batches=[])
    require(lines[0] == "blackframe 256 1", "Expected Count8 masks and Detect failure")
    parsed["blackframe"] = dict(masks=256, rejectedZero=1)
    tag, version, cpus, machine = lines[1].split()
    require(tag == "host" and cpus == "1", "Different worker setting")
    parsed["host"] = dict(version=version, processors=int(cpus), machine=machine)
    for line in lines[2:]:
        kind, *values = line.split()
        if kind == "checked":
            name, count = values
            require(name not in parsed["checked"], "Replayed correctness check")
            parsed["checked"][name] = int(count)
        elif kind == "shape":
            name, *fields, code = values
            require(name not in parsed["shape"], "Replayed shape")
            shape = dict(zip(("hint", "bytes", "getters", "helpers"), map(int, fields), strict=True))
            parsed["shape"][name] = shape | dict(entry=code)
        elif kind == "batch":
            block, name, result, ticks, frequency, allocated = values
            parsed["batches"].append([int(block), name, int(result), int(ticks), int(frequency), int(allocated)])
        else:
            raise ValueError("Unexpected probe output " + line)
    return parsed


def check_sample(raw, blocks, cil):
    require(raw["blackframe"] == dict(masks=256, rejectedZero=1), "Missing BlackFrame checks")
    require(raw["checked"] == dict.fromkeys(CASES, PAIRS + 25), "Missing output comparison")
    before = raw["arm"] == "before"
    if raw["engine"] == "jit":
        require(list(raw["shape"]) == CASES, "Missing emitted methods")
        for name, body in raw["shape"].items():
            frame = name in {"Serial", "Detect"} or (before and name in {"Count8",
                "Branch33", "Fan66", "Shared66", "Dead32", "UnusedDivision", "Cross", "Nested"})
            split = not before and name in {"Cross", "Nested"}
            require((body["getters"] > 0) == frame and (body["helpers"] > 0) == split and
                    0 < body["bytes"] < 8192, f"Wrong body for {name}: {body}")
            if not before:
                decision = cil[name]
                expected = "getter-frame" if frame else "integer-regions" if split else "integer-stack"
                require(decision["strategy"] == expected and body["hint"] == int(decision["inlineHint"])
                        and body["helpers"] == len(decision.get("sharedSlots", []))
                        and body["bytes"] <= 80 * decision["slots"],
                        f"Inspection disagrees with emitted method {name}")
        if not before:
            for original, modified in (("Base31", "Dead32"), ("Linear32", "UnusedDivision")):
                require(raw["shape"][original] == raw["shape"][modified], "Unreachable work changed emitted IL")
            require(cil["Count8"]["reason"] == "conditional-dag" and cil["Count8"]["slots"] == 48
                    and cil["Count8"]["expandedOccurrences"] == "55"
                    and cil["Detect"]["reason"] == "partial-arithmetic", "Wrong BlackFrame decisions")
            for name, slots, size in (("Branch32", 32, 62), ("Branch33", 33, 64), ("Fan64", 32, 64),
                                      ("Fan66", 32, 66), ("Shared64", 11, 64), ("Shared66", 11, 66)):
                require((cil[name]["slots"], cil[name]["expandedOccurrences"]) == (slots, str(size))
                        and cil[name]["inlineHint"] == (slots <= 32 and size <= 64), "Wrong boundary " + name)
    else:
        require(not raw["shape"], "Native run cannot inspect IL")
    expected = [(b, name) for b in range(-4 if blocks else 0, blocks) for name in (CASES if b % 2 == 0 else reversed(CASES))]
    require([(b, name) for b, name, *_ in raw["batches"]] == expected, "Different batch count or order")
    digests = {}
    for b, name, value, ticks, frequency, allocated in raw["batches"]:
        require(0 <= value < 2**32 and digests.setdefault(name, value) == value, "Inconsistent outputs")
        require(ticks > 0 and frequency > 0 and allocated >= 0, "Invalid timing or allocation")
        require(type(ticks) is int and type(frequency) is int and type(allocated) is int, "Expected raw counters")
    return digests


def order():
    # Reverse both engine and revision order to balance launch position.
    runs = [("jit", "before"), ("jit", "after"), ("aot", "before"), ("aot", "after")]
    for i in range(ROUNDS):
        yield from (runs if i % 2 == 0 else reversed(runs))


def verify(data):
    require(data["schema"] == "give.cil-limits.v1" and
            datetime.fromisoformat(data["started"]) < datetime.fromisoformat(data["finished"]),
            "Different schema or invalid dates")
    for arm in ("before", "after"):
        require(re.fullmatch("[0-9a-f]{40}", data[arm]["revision"]) and
                all(re.fullmatch("[0-9a-f]{64}", data[arm][key]) for key in
                    ("assembly", "archive", "runtime", "plan", "api", "jit", "aot")), "Invalid revision or digest")
        require(list(data[arm]["cil"]) == CASES and list(data[arm]["cpu"]) == CASES, "Missing inspected exports")
    for file in ("fixture.py", "Program.cs", "Probe.csproj"):
        require(data["driver"][file] == digest(HERE / file), "Probe changed " + file)
    require(data["source"] == digest(HERE.parent / "Discovery/BlackFrame.gv"), "Different Count8 source")
    require(data["before"]["revision"] == BASE and data["before"]["revision"] != data["after"]["revision"],
            "Wrong baseline or no revision change")
    require(data["input"] == DATA and data["pairs"] == PAIRS and data["tiering"] == 0, "Different work")
    for key in ("runtime", "plan", "api", "cpu", "jit", "hostFiles"):
        require(data["before"][key] == data["after"][key], "Different " + key)
    require(data["before"]["assembly"] != data["after"]["assembly"], "No change in emitted library")
    require([(p["engine"], p["arm"]) for p in data["runs"]] == list(order()), "Missing or reordered processes")
    shapes, results = {}, None
    for proc in data["runs"]:
        arm = proc["arm"]
        require(proc["host"]["processors"] == 1 and proc["host"] == data["runs"][0]["host"]
                and data["runtimeVersion"] in (None, proc["host"]["version"]),
                "Changed architecture, .NET version or worker setting")
        digests = check_sample(proc, BATCHES, data[arm]["cil"])
        require(results is None or results == digests, "Output digests differ across processes")
        results = digests
        if proc["engine"] == "jit":
            require(shapes.setdefault(arm, proc["shape"]) == proc["shape"], "Method shape changed")
    require(results == expected_digests(), "Wrong output digest in timed batches")
    print("Maximum managed allocation per measured batch",
          max(row[-1] for proc in data["runs"] for row in proc["batches"] if row[0] >= 0))
    for engine in ("jit", "aot"):
        print(engine.upper(), "median ns per pair, before and after")
        for name in CASES:
            def times(arm):
                return [statistics.median(ticks * 1e9 / freq / PAIRS for b, n, _, ticks, freq, _ in r["batches"]
                                          if b >= 0 and n == name)
                        for r in data["runs"] if (r["engine"], r["arm"]) == (engine, arm)]
            old, new = (statistics.median(times(arm)) for arm in ("before", "after"))
            print(f"{name:16} {old:8.3f} {new:8.3f} {old / new:7.2f}x")
    print(f"PASS {len(CASES)} functions, {len(data['runs'])} processes, {PAIRS} inputs plus 25 corners")


def measure(work, revision):
    work.mkdir(parents=True)
    generate(work)
    data = dict(schema="give.cil-limits.v1", source=digest(work / "BlackFrame.gv"),
                input=digest(work / "records.bin"), pairs=PAIRS, tiering=0, os=platform.platform(),
                machine=platform.machine(), runtimeVersion=ENV.get("GIVE_RUNTIME_VERSION"),
                sdk=invoke("dotnet", "--version").decode().strip(), started=datetime.now(timezone.utc).isoformat(),
                driver={name: digest(HERE / name) for name in ("Probe.csproj", "Program.cs", "run.py", "fixture.py")},
                runs=[])
    for arm, ref in (("before", BASE), ("after", revision)):
        folder = work / arm
        source = folder / "source"
        source.mkdir(parents=True)
        archive = folder / "source.tar"
        pin = invoke("git", "rev-parse", "--verify", ref + "^{commit}").decode().strip()
        invoke("git", "archive", "--output", archive, pin)
        invoke("tar", "-xf", archive, cwd=source)
        invoke("dotnet", "build", "Experiments/Library", *BUILD, cwd=source)
        info = compile_library(work, arm, source / CLI)
        if arm == "before":
            host = build_probe(work, arm, publish=True)
        else:
            shutil.copytree(work / "before/jit", folder / "jit")
            shutil.copyfile(folder / "lib/Limits.dll", folder / "jit/Limits.dll")
            require(digest(folder / "jit/Probe.dll") == host, "Changed JIT caller")
        require(digest(folder / "jit/Limits.dll") == info["assembly"] and
                digest(folder / "jit/Monad.Runtime.dll") == info["runtime"], "Wrong deployed pieces")
        files = {file.name: digest(file) for file in (folder / "jit").iterdir()
                 if file.is_file() and file.name != "Limits.dll"}
        data[arm] = info | dict(revision=pin, archive=digest(archive), jit=host, hostFiles=files,
                                aot=build_probe(work, arm, native=True))
        print("Built", arm, pin, flush=True)
    for engine, arm in order():
        data["runs"].append(sample(work, engine, arm, BATCHES))
    data["finished"] = datetime.now(timezone.utc).isoformat()
    (work / "evidence.json").write_text(json.dumps(data, separators=(",", ":")) + "\n")
    verify(data)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument("--check", action="store_true", help="check current compiler and JIT shapes without timing")
    group.add_argument("--verify", type=Path, help="replay archived evidence offline")
    group.add_argument("--measure", type=Path, help="new output directory for a paired JIT and Native AOT campaign")
    parser.add_argument("--revision", default="HEAD")
    args = parser.parse_args()
    if args.verify:
        raw = args.verify.read_bytes()
        verify(json.loads(gzip.decompress(raw) if args.verify.suffix == ".gz" else raw))
        return
    LAB.mkdir(parents=True, exist_ok=True)
    if args.check:
        with tempfile.TemporaryDirectory(dir=LAB, prefix="cil-limits-") as dest:
            work = Path(dest)
            generate(work)
            info = compile_library(work, "after", ROOT / CLI)
            build_probe(work, "after")
            check_sample(sample(work, "jit", "after", 0), 0, info["cil"])
            print(f"PASS {len(CASES)} persisted methods, {PAIRS} pairs and 25 corners each")
        return
    with (LAB / "measure.lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        measure(args.measure.resolve(), args.revision)


if __name__ == "__main__":
    main()
