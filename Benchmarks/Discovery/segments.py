"""Exercise the same frame decisions with no application-owned scan loop."""
import argparse
import json
import platform
import statistics
import tempfile
import time
from pathlib import Path

from run import HERE, ROOT, ENV, generate, oracle, commands, execute, records, sha, build


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--offline", action="store_true", help="Skip FFmpeg and process timing for CI")
    args = parser.parse_args()
    (ROOT / "tmp").mkdir(exist_ok=True)
    work = tempfile.mkdtemp(dir=ROOT / "tmp", prefix="segments-")
    work = Path(work)
    old = build(work)
    compiler = work / "bin/Library/release/Monad.Library.dll"
    plan = work / "frames.json"
    plan.write_text(execute("dotnet", compiler, "project-plan", HERE / "Frames.gv"))
    rules = work / "segments"
    execute("dotnet", compiler, "compile-plan", "--target", "cil", plan, rules)
    for name in [HERE / "SegmentHost", ROOT / "Experiments/RecordRunner"]:
        execute("dotnet", "build", name, "-c", "Release", "-m:2", "--artifacts-path", work,
                f"-p:RuleDir={rules}", "-v:q")
    host = work / "bin/SegmentHost/release/SegmentHost.dll"
    runner = work / "bin/RecordRunner/release/RecordRunner.dll"
    if any((host.parent / ("Monad." + name + ".dll")).exists()
           for name in ["Compiler", "Library", "Computation", "MapExecution"]):
        raise RuntimeError("Compiler or graph interpreter leaked into segment host")
    frames = generate()
    path = work / "frames.gray"
    path.write_bytes(b"".join(frames))
    expected = oracle(frames, 32, 98)
    if len(expected) != 42:
        raise ValueError("Unexpected frame fixture")
    pairs = [list(p) for p in expected]
    decimal = [list(map(str, p)) for p in expected]
    node = ["node", "Experiments/PipelineJS/run.cjs"]
    for command in (["dotnet", runner], node, node + ["--wasm"]):
        if json.loads(execute(*command, plan, path)) != decimal:
            raise ValueError(f"Frame mismatch in {command}")
    program = ["dotnet", host, "scan", path]
    if json.loads(execute(*program)) != pairs:
        raise ValueError("Compiled streaming host mismatch")

    # Measure separate warmed batches with the existing harness settings.
    kernel = json.loads(execute("dotnet", host, "kernel", path))
    samples = kernel["samples"]
    if [s["round"] for s in samples] != list(range(-2, 6)) or any(
            s.pop("pairs") != pairs or s["ticks"] <= 0 for s in samples):
        raise ValueError("Incorrect segment sample")
    baseline = json.loads(execute("dotnet", old, "kernel", path, "14400", "32", "98"))
    codes = [0] * len(frames)
    for index, percent in expected:
        codes[index] = percent + 1
    if len(baseline["samples"]) != 12 or any(s.pop("codes") != codes for s in baseline["samples"]):
        raise ValueError("Incorrect scalar sample")
    warm = {"segments": statistics.median(s["ticks"] for s in samples[2:]) * 1e9 / kernel["frequency"]}
    for arm in ["cs", "ms"]:
        subset = [s["ticks"] for s in baseline["samples"] if s["arm"] == arm]
        if len(subset) != 6 or min(subset) <= 0:
            raise ValueError("Missing scalar timing")
        warm[arm] = statistics.median(subset) * 1e9 / baseline["frequency"]

    launches, medians = [], {}
    if not args.offline:
        variants = commands(old, path, 32, 98) | {"segments": program}
        for n in range(6):
            # Rotate the first arm and reverse the order for a balanced set of six.
            order = list(variants)
            order = order[n % 3:] + order[:n % 3]
            for arm in (order if n < 3 else reversed(order)):
                start = time.perf_counter_ns()
                text = execute(*variants[arm])
                ns = time.perf_counter_ns() - start
                if not (json.loads(text) == pairs if arm == "segments" else records(arm, text) == expected):
                    raise ValueError(f"Incorrect output in {arm}")
                launches.append(dict(round=n, arm=arm, ns=ns, stdoutSha256=sha(text.encode())))
        medians = {arm: statistics.median(s["ns"] for s in launches if s["arm"] == arm) for arm in variants}
    artifacts = [plan, path, rules / "SegmentPipeline.dll", rules / "Monad.Runtime.dll", host, old,
                 host.parent / "RecordBcl.dll", old.parent / "BlackFrame.dll"]
    evidence = dict(schema="give.frame-study.v1", host=platform.platform(), sdk=execute("dotnet", "--version").strip(),
                    ffmpeg=None if args.offline else execute("ffmpeg", "-version").splitlines()[0],
                    tiering=ENV["DOTNET_TieredCompilation"], cpus=ENV["DOTNET_PROCESSOR_COUNT"],
                    hashes={str(f.relative_to(work)): sha(f.read_bytes()) for f in artifacts},
                    frames=len(frames), pairs=pairs, kernel=kernel, baseline=baseline,
                    process=launches, warmMedianNs=warm, processMedianNs=medians)
    out = work / "evidence.json"
    out.write_text(json.dumps(evidence, indent=2))
    print("PASS", out, "warm ns", warm, "process ns", medians)


if __name__ == "__main__":
    main()
