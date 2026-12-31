"""Retest the survey's warm segment scan and host copy across fresh processes."""
import argparse
from datetime import datetime, timezone
from functools import lru_cache
import gzip
import json
import os
from pathlib import Path
import shutil
from statistics import median
import subprocess

from empty_stage import PROJECT
from evidence import HERE, ORDER, clock, digest, history, parse, require
import survey

PROGRAM = HERE / "ByteCopy.cs"
FRAME = "blackframe/gray8/segments/1/warm-scan/ms"
MEMORY = "tmp/survey/memory.out"
BIN = "bin/SegmentHost/release/"
LENGTHS = (4096, 98304, 1048576)
REPEATS = 17


@lru_cache(maxsize=1)
def copy_content():
    # Independently reconstruct the input with Python's unbounded integers.
    buf, state = bytearray(max(LENGTHS)), 123456789
    for i in range(len(buf)):
        state ^= state << 13 & 0xffffffff
        state ^= state >> 17
        state ^= state << 5 & 0xffffffff
        buf[i] = state & 255
    return {n: digest(buf[:n]).upper() for n in LENGTHS}


def order():
    # Alternate both the pair direction and the order of the pairs.
    for repeat in range(REPEATS):
        for arm in (ORDER if repeat % 2 == 0 else reversed(ORDER)):
            yield repeat, arm


def inputs(root, name, workspace=None, raw=None):
    saved = survey.read(root, name)
    original = survey.check(saved, parse((root / name / "manifest.json").read_bytes()))
    frame = next(r for r in original["metrics"] if r["id"] == FRAME)
    key = frame["evidence"]
    if workspace is not None:
        raw = {file: (workspace / file).read_bytes().decode() for file in (key, MEMORY)}
    require(set(raw) == {key, MEMORY} and
            all(digest(text.encode()) == original["evidence_sha256"][k] for k, text in raw.items()),
            "Wrong original observations")
    source, memory = parse(raw[key]), parse(raw[MEMORY])
    hashes = source["hashes"]
    runtime = memory["environment"]
    require(hashes["segments/Monad.Runtime.dll"] == runtime["runtimeSha256"].lower() and
            hashes["frames.gray"] == frame["input_sha256"] and
            digest(history.canonical(source["pairs"])) == frame["work"]["records"] and
            len(source["pairs"]) == 42, "Different input or runtime in survey")
    trials = {r["snapshotBytes"]: r for r in memory["trials"] if r["variant"] == "host-private-copy"}
    require(set(trials) == set(LENGTHS) and source["cpus"] == "1" and source["tiering"] == "0"
            and runtime["tiered"] == "0" and runtime["processors"] == 2, "Unexpected host policy")
    return raw, key, source, memory, trials


def prepare(root, name, workspace):
    raw, key, source, _, _ = inputs(root, name, workspace=workspace)
    folder = (workspace / key).parent
    for item, original in source["hashes"].items():
        require(digest((folder / item).read_bytes()) == original, "Different survey artifact " + item)
    for dll in ("Monad.Runtime.dll", "SegmentPipeline.dll"):
        require(digest((folder / BIN / dll).read_bytes()) == source["hashes"]["segments/" + dll],
                "Different deployed assembly")
    return raw, folder


def measure(root, scratch, workspaces):
    captures, folders = {}, {}
    for name, work in workspaces.items():
        captures[name], folders[name] = prepare(root, name, work)
    # One benchmark binary, run against the exact two runtime images.
    compiler = scratch / "build"
    (compiler / "input").mkdir(parents=True)
    shutil.copyfile(PROGRAM, compiler / PROGRAM.name)
    (compiler / "Copy.csproj").write_text(PROJECT)
    shutil.copyfile(folders[ORDER[0]] / BIN / "Monad.Runtime.dll", compiler / "input/Monad.Runtime.dll")
    subprocess.run(["dotnet", "build", "-c", "Release", "-m:1", "-v:q", "-nr:false"], cwd=compiler, check=True)
    driver = digest((compiler / "bin/Release/net10.0/Copy.dll").read_bytes())
    for name, folder in folders.items():
        shutil.copytree(compiler / "bin/Release/net10.0", scratch / name)
        shutil.copyfile(folder / BIN / "Monad.Runtime.dll", scratch / name / "Monad.Runtime.dll")
    common = os.environ | dict(DOTNET_TieredCompilation="0", DOTNET_CLI_TELEMETRY_OPTOUT="1", LC_ALL="C")
    doc = dict(schema="give.preview.survey-repeat.v1", source=digest(PROGRAM.read_bytes()), driver=driver,
               originals=captures, started=datetime.now(timezone.utc).isoformat(), repeats=[])
    for i, name in order():
        folder = folders[name]
        segment = ["dotnet", folder / BIN / "SegmentHost.dll", "kernel", folder / "frames.gray"]
        copy = ["dotnet", scratch / name / "Copy.dll"]
        frame = parse(subprocess.check_output(segment, timeout=30, cwd=workspaces[name],
                                              env=common | dict(DOTNET_PROCESSOR_COUNT="1")))
        data = parse(subprocess.check_output(copy, timeout=30, cwd=scratch,
                                             env=common | dict(DOTNET_PROCESSOR_COUNT="2")))
        doc["repeats"].append(dict(index=i, arm=name, frame=frame, copy=data))
    doc["finished"] = datetime.now(timezone.utc).isoformat()
    for name, folder in folders.items():
        require(prepare(root, name, workspaces[name]) == (captures[name], folder), "Changed original")
    return doc


def check(doc, root):
    require(doc["schema"] == "give.preview.survey-repeat.v1" and doc["source"] == digest(PROGRAM.read_bytes())
            and set(doc["originals"]) == set(ORDER) and clock(doc["started"]) < clock(doc["finished"]),
            "Unrecognized repeat")
    history.digest(doc["driver"])
    refs = {name: inputs(root, name, raw=doc["originals"][name]) for name in ORDER}
    require(len({(source["hashes"]["segments/SegmentPipeline.dll"], source["hashes"]["frames.gray"],
                  memory["sourceSha256"]) for _, _, source, memory, _ in refs.values()}) == 1,
            "Different generated scan code or input data")
    for revision in ("baseline", "preview"):
        require(refs[revision+"-a"][3]["environment"]["runtimeSha256"] ==
                refs[revision+"-b"][3]["environment"]["runtimeSha256"], "Different runtime between repeats")
    timings = {name: {"scanMs": [], **{str(n): [] for n in LENGTHS}} for name in ORDER}
    allocations = {name: {str(n): [] for n in LENGTHS} for name in ORDER}
    for (index, name), sample in zip(order(), doc["repeats"], strict=True):
        require((sample["index"], sample["arm"]) == (index, name), "Unexpected repeat order")
        _, _, source, memory, trials = refs[name]
        frame, copy = sample["frame"], sample["copy"]
        host = memory["environment"]
        require(frame["frequency"] == source["kernel"]["frequency"]
                and copy["assembly"] == host["runtimeSha256"] and copy["driver"].lower() == doc["driver"]
                and copy["input"] == memory["sourceSha256"] and copy["frequency"] == host["hz"]
                and all(copy[k] == host[k] for k in ("runtime", "os", "arch", "tiered", "processors", "serverGc")),
                "Changed clocks, data or runtime")
        values = []
        for row, expected in zip(frame["samples"], source["kernel"]["samples"], strict=True):
            require(row["pairs"] == source["pairs"] and row["round"] == expected["round"]
                    and row["allocated"] == expected["allocated"] and row["ticks"] > 0, "Different frame work")
            if row["round"] >= 0:
                values.append(1000 * row["ticks"] / frame["frequency"])
        require(len(values) == 6, "Missing scan samples")
        timings[name]["scanMs"].append(median(values))
        for n, single in zip(LENGTHS, copy["checks"], strict=True):
            require(single["length"] == n and single["content"] == copy_content()[n] and
                    single["single"] == trials[n]["medianBytes"], "Different private copy or single-call cost")
        values = {str(n): [] for n in LENGTHS}
        blocks = ((n, b) for n in LENGTHS for b in range(-2, 9))
        for (n, b), row in zip(blocks, copy["samples"], strict=True):
            expected = trials[n]
            require(row["length"] == n and row["block"] == b and row["count"] == 16 * expected["iterations"]
                    and row["checksum"] == expected["expectedU32"] * row["count"]
                    and type(row["total"]) is int and row["total"] >= n * row["count"]
                    and row["ticks"] > 0 and row["collections"] >= 0, "Different copy work")
            if b >= 0:
                allocations[name][str(n)].append(row["total"] / row["count"])
                values[str(n)].append(1e9 * row["ticks"] / copy["frequency"] / row["count"])
        for n, observations in values.items():
            timings[name][n].append(median(observations))
    result = {name: {key: dict(median=median(v), processes=v) for key, v in observations.items()}
              for name, observations in timings.items()}
    for name, lengths in allocations.items():
        for key, samples in lengths.items():
            result[name][key]["bytesPerCopy"] = dict(median=median(samples), low=min(samples), high=max(samples))
    return result


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--evidence", type=Path, default=HERE / "evidence")
    cli.add_argument("--scratch", type=Path)
    cli.add_argument("--json", type=Path, help="Write the medians of each process and arm")
    for name in ORDER:
        cli.add_argument("--" + name, type=Path)
    args = cli.parse_args()
    path = args.evidence / "survey/repeat.json.gz"
    workspaces = {n: getattr(args, n.replace("-", "_")) for n in ORDER}
    if args.scratch and all(workspaces.values()):
        import fcntl
        with (args.evidence.resolve().parent / "measure.lock").open("a") as lock:
            fcntl.flock(lock, fcntl.LOCK_EX)
            args.scratch.mkdir(parents=True)
            captured = measure(args.evidence, args.scratch.resolve(), {k: p.resolve() for k, p in workspaces.items()})
        payload = history.canonical(captured)
        trial = args.scratch / "repeat.json.gz"
        trial.write_bytes(gzip.compress(payload, mtime=0))
        results = check(captured, args.evidence)
        require(b"/Users/" not in payload and b"/home/" not in payload, "Unexpected local path")
        with path.open("xb") as dest:
            dest.write(trial.read_bytes())
    elif not args.scratch and not any(workspaces.values()):
        results = check(parse(gzip.decompress(path.read_bytes())), args.evidence)
    else:
        cli.error("Specify a new scratch directory and all four survey workspaces, or omit all for offline replay.")
    if args.json:
        with args.json.open("x") as out:
            json.dump(results, out, indent=2, allow_nan=False)
    for key in results[ORDER[0]]:
        print(key if key == "scanMs" else key + " bytes, ns/copy",
              *(f"{n} {results[n][key]['median']:.5f}" for n in ORDER))
