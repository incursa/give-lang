"""Compare a generated video with FFmpeg blackframe. All outputs go under tmp/."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import statistics
import subprocess
import sys
import tempfile
import time

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
WIDTH, HEIGHT = 160, 90
PIXELS = WIDTH * HEIGHT
ENV = dict(os.environ, DOTNET_PROCESSOR_COUNT="1", DOTNET_TieredCompilation="0",
           DOTNET_CLI_TELEMETRY_OPTOUT="1", LC_ALL="C")


def execute(*cmd):
    result = subprocess.run(cmd, cwd=ROOT, env=ENV, timeout=180, text=True, stdout=subprocess.PIPE)
    if result.returncode:
        print(result.stdout, file=sys.stderr)
        result.check_returncode()
    return result.stdout


def sha(data):
    return hashlib.sha256(data).hexdigest()


def build(work):
    def compile_project(project, *options):
        execute("dotnet", "build", project, "-c", "Release", "-m:2",
                "--artifacts-path", work, "-p:UseSharedCompilation=false",
                "-p:NuGetAudit=false", *options)

    compile_project("Experiments/Library")
    dll = work / "bin/Library/release/Monad.Library.dll"
    execute("dotnet", dll, "build", HERE / "BlackFrame.msproj.json", work / "rules")
    compile_project(HERE / "Host.csproj", f"-p:RuleDir={work / 'rules'}")
    return work / "bin/Host/release/Host.dll"


def generate():
    # Exact cutoff and adjacent counts, including two fractional percentages.
    cutoff = PIXELS * 98 // 100
    counts = (0, PIXELS, cutoff - 1, cutoff, cutoff + 1, PIXELS - 1)
    frames = [bytes([31]) * n + bytes([32]) * (PIXELS - n) for n in counts]
    frames += [bytes(PIXELS), bytes([255]) * PIXELS]
    # Modulus 34 intentionally alternates between only two values (step 17).
    for n in range(56):
        frames.append(bytes((i * 17 + n) % (30 + n % 6) for i in range(PIXELS)))
    return frames


def oracle(frames, threshold, amount):
    # Histogram sum provides a separate implementation from either scan loop.
    result = []
    for n, frame in enumerate(frames):
        histogram = [0] * 256
        for value in frame:
            histogram[value] += 1
        percent = sum(histogram[:threshold]) * 100 // len(frame)
        if percent >= amount:
            result.append((n, percent))
    return result


def commands(host, path, threshold, amount):
    return {
        "ms_host": ["dotnet", host, "scan", path, str(PIXELS), str(threshold), str(amount)],
        "ffmpeg": ["ffmpeg", "-nostdin", "-v", "error", "-filter_threads", "1",
                   "-threads", "1", "-f", "rawvideo", "-pixel_format", "gray",
                   "-video_size", f"{WIDTH}x{HEIGHT}", "-framerate", "25", "-i", path,
                   "-vf", f"blackframe=amount={amount}:threshold={threshold},"
                   "metadata=mode=print:key=lavfi.blackframe.pblack:file=-",
                   "-threads", "1", "-f", "null", "-"]
    }


def records(arm, output):
    lines = output.splitlines()
    if arm == "ms_host":
        return [tuple(map(int, line.split())) for line in lines]
    if len(lines) % 2:
        raise ValueError("incomplete FFmpeg metadata")
    pairs = []
    for header, value in zip(lines[::2], lines[1::2]):
        frame = re.fullmatch(r"frame:(\d+)\s+pts:\s*(\d+)\s+pts_time:\S+\s*", header)
        percent = re.fullmatch(r"lavfi\.blackframe\.pblack=(\d+)", value)
        if not frame or not percent or frame[1] != frame[2]:
            raise ValueError(f"unexpected FFmpeg metadata {header!r} {value!r}")
        pairs.append((int(frame[1]), int(percent[1])))
    return pairs


def compare(host, path, frames, threshold, amount, repeats):
    expected = oracle(frames, threshold, amount)
    codes = [0] * len(frames)
    for n, percent in expected:
        codes[n] = percent + 1
    kernel = json.loads(execute("dotnet", host, "kernel", path, str(PIXELS),
                                str(threshold), str(amount)))
    arms = ["ms", "cs"]
    if len(kernel["samples"]) != 12:
        raise ValueError("missing A samples")
    for i, sample in enumerate(kernel["samples"]):
        pair, position = divmod(i, 2)
        if (sample["arm"] != arms[(pair + position) % 2] or sample["round"] != pair or
                sample["ticks"] <= 0 or sample.pop("codes") != codes):
            raise ValueError(f"incorrect A sample {i}")
    kernel["median_ns"] = {
        arm: round(statistics.median(s["ticks"] for s in kernel["samples"] if s["arm"] == arm)
                   * 1e9 / kernel["frequency"]) for arm in arms}
    cmds = commands(host, path, threshold, amount)
    samples = []
    for n in range(repeats):
        for arm in (reversed(cmds) if n % 2 else cmds):
            start = time.perf_counter_ns()
            output = execute(*cmds[arm])
            elapsed = time.perf_counter_ns() - start
            if records(arm, output) != expected:
                raise ValueError(f"incorrect B output for {arm} at {threshold=} {amount=}")
            samples.append(dict(round=n, arm=arm, ns=elapsed, output_sha256=sha(output.encode())))
    return dict(threshold=threshold, amount=amount, records=expected, suppressed=len(frames)-len(expected),
                A=kernel, B=dict(samples=samples, median_ns={
                    arm: statistics.median(s["ns"] for s in samples if s["arm"] == arm)
                    for arm in cmds}))


def harness_reports(script, host, path, run, frame_count):
    # Replay each complete command only after semantic validation of its stdout.
    for arm, cmd in commands(host, path.relative_to(ROOT), run["threshold"], run["amount"]).items():
        digests = {s["output_sha256"] for s in run["B"]["samples"] if s["arm"] == arm}
        if len(digests) != 1:
            raise ValueError(f"unstable {arm} output")
        out = path.parent / f"track-B-{arm}.json"
        artifacts = []
        if arm == "ms_host":
            for name in ("Host.dll", "BlackFrame.dll", "Monad.Runtime.dll"):
                artifacts.extend(["--artifact", host.with_name(name)])
        print(execute(sys.executable, script, "--name", "blackframe", "--variant", arm,
                      "--source", "discovery.blackframe.v1", "--track", "B",
                      "--input", "generated-gray8-v1", "--input-file", path.relative_to(ROOT),
                      "--workers", "1", "--unit", "frames", "--units", str(frame_count),
                      "--expect-sha256", digests.pop(), "--out", out.relative_to(ROOT),
                      *artifacts, "--", *cmd).strip())


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="also exercise edge cases")
    parser.add_argument("--harness", type=Path, help="also run B through Benchmarks/Harness/run.py")
    args = parser.parse_args()
    (ROOT / "tmp").mkdir(exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix="discovery-", dir=ROOT / "tmp"))
    print(work.relative_to(ROOT), flush=True)
    version = execute("ffmpeg", "-version").splitlines()[0]
    host = build(work)
    frames = generate()
    data = b"".join(frames)
    path = work / "frames.gray"
    path.write_bytes(data)
    run = compare(host, path, frames, 32, 98, 6)
    checks = []
    exhaustive = None
    if args.check:
        exhaustive = json.loads(execute("dotnet", host, "check", str(PIXELS)))
        if exhaustive != {"masks": 256, "decisions": (PIXELS + 1) * 101}:
            raise ValueError("incomplete export checks")
        if run["records"][:5] != [(1, 100), (3, 98), (4, 98), (5, 99), (6, 100)]:
            raise ValueError("cutoff cases changed")
        for threshold, amount, count in [(0, 0, 64), (0, 1, 0), (32, 0, 64),
                                         (32, 100, 39), (255, 100, 63)]:
            check = compare(host, path, frames, threshold, amount, 1)
            if len(check["records"]) != count:
                raise ValueError(f"unexpected record count for {threshold=} {amount=}")
            checks.append(check)
    if args.harness:
        harness_reports(args.harness.resolve(), host.relative_to(ROOT), path, run, len(frames))
    api = json.loads((work / "rules/api.json").read_text())
    sources = {name: sha((HERE / name).read_bytes()) for name in (
        "BlackFrame.gv", "BlackFrame.msproj.json", "Host.cs.in", "Host.csproj",
        "run.py", "validate.py", "candidates.json")}
    evidence = dict(schema="discovery.blackframe.v1", exploratory=True,
                    platform=[platform.system(), platform.release(), platform.machine()],
                    host_sha256=sha(host.read_bytes()),
                    sdk=execute("dotnet", "--version").strip(), ffmpeg=version,
                    ffmpeg_license=execute("ffmpeg", "-hide_banner", "-L").splitlines()[:4],
                    python=platform.python_version(), sources=sources,
                    compiled={key: api[key] for key in ("assemblySha256", "runtimeSha256")},
                    input=dict(kind="generated gray8", width=WIDTH, height=HEIGHT,
                               frames=len(frames), sha256=sha(data)),
                    work=dict(count8=len(data)//8, detect=len(frames), async_tasks=0,
                              workers=1, tiered_compilation=False),
                    primary=run, extra_checks=checks, exhaustive=exhaustive)
    out = work / "evidence.json"
    out.write_text(json.dumps(evidence, indent=2) + "\n")
    print("PASS", out.relative_to(ROOT), "A ns", run["A"]["median_ns"],
          "B ns", run["B"]["median_ns"], "reported", len(run["records"]))


if __name__ == "__main__":
    main()
