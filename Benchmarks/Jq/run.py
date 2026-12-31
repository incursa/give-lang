"""Compare two complete process invocations on a generated common input domain."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import resource
import shutil
import statistics
import subprocess
import tempfile
import time

ROOT = Path(__file__).resolve().parents[2]
CASE = Path("Benchmarks/Jq")
ENV = dict(os.environ, LC_ALL="C", DOTNET_PROCESSOR_COUNT="1",
           DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1")
MODES = ("full", "take10")


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def invoke(cmd):
    return subprocess.run(cmd, cwd=ROOT, env=ENV, capture_output=True, timeout=120)


def success(result):
    if result.returncode:
        raise RuntimeError(f"exit {result.returncode} for {result.args}: "
                           f"{result.stderr[:800]!r} {result.stdout[-800:]!r}")
    return result.stdout


def prepare(work, binaries, jq_only):
    if jq_only:
        return None
    if binaries:
        compiler = binaries / "Monad.Library.dll"
        runner = binaries / "RecordRunner.dll"
    else:
        for project in ("Library", "RecordRunner"):
            success(invoke(["dotnet", "build", f"Experiments/{project}", "-c", "Release",
                            "-m:2", "-v:q", "--artifacts-path", str(ROOT / work / "build")]))
        compiler = work / "build/bin/Library/release/Monad.Library.dll"
        runner = work / "build/bin/RecordRunner/release/RecordRunner.dll"

    # Keep both cases identical except for the terminal prefix operation.
    text = (CASE / "Case.gv").read_text()
    terminal = "return Sum(scores);"
    if text.count(terminal) != 1:
        raise ValueError("unexpected full case")
    (work / "Case.gv").write_text(text.replace(
        terminal, "var some = Take(scores, 10);\n    return Sum(some);"))
    shutil.copyfile(CASE / "Case.gv.json", work / "Case.gv.json")
    for mode, folder in zip(MODES, (CASE, work)):
        plan = success(invoke(["dotnet", compiler, "project-plan", folder / "Case.gv.json"]))
        doc = json.loads(plan)
        if (doc["schema"] != "monad.pipeline.v2" or doc["decode"]["name"] != "Numbers.Int32"
                or [s["kind"] for s in doc["stages"]] != ["filter", "map", "filter", "map"]
                or doc.get("take") != (10 if mode == "take10" else None)
                or doc["reduction"] != "sum" or doc["bins"] != 1):
            raise ValueError(f"unexpected {mode} plan")
        (work / f"{mode}.json").write_bytes(plan)
    return runner


def generate(rows, rate):
    # The permutation visits every residue once per hundred lines.
    for i in range(rows):
        rank = (73 * i + 31) % 100
        magnitude = (7919 * i + 17) % 100000
        if rank < rate:
            yield 100000 + magnitude
        elif rank % 2:
            yield -100000 - magnitude
        else:
            yield 500000 + magnitude


def oracle(data, mode):
    # Derived closed form in unbounded Python arithmetic, evaluated from disk bytes.
    total = seen = passed = kept = 0
    for raw in data.splitlines():
        x = int(raw)
        if str(x).encode() != raw or not -(2**31) <= x <= 715827882:
            raise ValueError("outside the canonical, non-overflow comparison domain")
        seen += 1
        if x < 0:
            continue
        passed += 1
        if x <= 333335:
            total += 6 * x - 13
            kept += 1
            if abs(total) >= 2**53:
                raise ValueError("outside exact integer range")
            if mode == "take10" and kept == 10:
                break
    return dict(sum=total, rows_needed=seen, after_first_filter=passed, reduced=kept)


def commands(work, runner, path, mode):
    arms = {"jq": ["jq", "-n", "--argjson", "take", json.dumps(mode == "take10"),
                   "-f", CASE / "Case.jq", path]}
    if runner:
        arms["give"] = ["dotnet", runner, work / f"{mode}.json", path, "1"]
    return arms


def check(arm, result, expected):
    output = success(result)
    target = str(expected).encode() if arm == "jq" else json.dumps([str(expected)]).encode()
    if output.strip() != target or result.stderr:
        raise ValueError(f"{arm} expected {target!r}, got {output!r}, {result.stderr[:300]!r}")


def controls(work, runner):
    from controls import cases, probes
    path = work / "control.jsonl"
    checks = []

    def test(label, data, mode, jq, give):
        path.write_bytes(data)
        outcomes = {}
        for name, cmd in commands(work, runner, path, mode).items():
            result = invoke(cmd)
            target = jq if name == "jq" else give
            if target is None:
                if result.returncode <= 0 or result.stdout or not result.stderr:
                    raise ValueError(f"{label} {name} expected clean failure, got {result}")
            else:
                check(name, result, target)
            outcomes[name] = dict(exit=result.returncode, value=target)
        checks.append(dict(case=label, mode=mode, results=outcomes))

    for label, data in cases():
        for mode in MODES:
            total = oracle(data, mode)["sum"]
            test(label, data, mode, total, total)
    for probe in probes():
        test(*probe)
    print(f"PASS {len(checks)} semantic controls", flush=True)
    return checks


def measure(arm, cmd, expected):
    # No concurrent children. Difference covers only this reaped subprocess.
    before = resource.getrusage(resource.RUSAGE_CHILDREN)
    start = time.perf_counter_ns()
    result = invoke(cmd)
    wall = time.perf_counter_ns() - start
    after = resource.getrusage(resource.RUSAGE_CHILDREN)
    check(arm, result, expected)
    user = round((after.ru_utime - before.ru_utime) * 1e9)
    system = round((after.ru_stime - before.ru_stime) * 1e9)
    return dict(arm=arm, wall_ns=wall, user_ns=user, system_ns=system,
                cpu_ns=user + system, output=result.stdout.decode().strip())


def sweep(work, runner, rows, rate, repeats):
    path = work / f"rows-{rows}-{rate}.jsonl"
    path.write_bytes(b"".join(f"{x}\n".encode() for x in generate(rows, rate)))
    data = path.read_bytes()
    initial = hashlib.sha256(data).hexdigest()
    for mode in MODES:
        expected = oracle(data, mode)
        expected["undemanded_rows"] = rows - expected["rows_needed"]
        arms = commands(work, runner, path, mode)
        samples = []
        for index in range(-1, repeats):
            for name in (reversed(arms) if index % 2 else arms):
                sample = measure(name, arms[name], expected["sum"])
                samples.append(dict(index=index, warmup=index < 0, **sample))
        if digest(path) != initial:
            raise ValueError("input changed during measurement")
        medians = {}
        for name in arms:
            measured = [s for s in samples if s["arm"] == name and not s["warmup"]]
            medians[name] = {k: statistics.median(s[k] for s in measured)
                             for k in ("wall_ns", "cpu_ns")}
        print(rows, rate, mode, expected["rows_needed"], expected["reduced"], medians, flush=True)
        yield dict(rows=rows, target_percent=rate, mode=mode, bytes=len(data),
                   sha256=initial, logical=expected,
                   medians=medians, samples=samples)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bin", type=Path, help="directory containing both prebuilt tools")
    parser.add_argument("--jq-only", action="store_true", help="exercise jq and oracle only")
    parser.add_argument("--check", action="store_true", help="also run semantic controls")
    parser.add_argument("--repeat", type=int, default=4)
    args = parser.parse_args()
    if args.repeat < 1 or (args.bin and args.jq_only):
        parser.error("need positive repeats and at most one of --bin or --jq-only")
    if args.bin:
        args.bin = args.bin.resolve()
    os.chdir(ROOT)
    Path("tmp").mkdir(exist_ok=True)
    work = Path(tempfile.mkdtemp(dir=ROOT / "tmp", prefix="jq-")).relative_to(ROOT)
    print(work, flush=True)
    runner = prepare(work, args.bin, args.jq_only)
    report = dict(schema="give.jq.v1", scope="B whole process", exploratory=True,
                  host=[platform.system(), platform.release(), platform.machine()],
                  jq=success(invoke(["jq", "--version"])).decode().strip(),
                  jq_sha256=digest(Path(shutil.which("jq"))),
                  python=platform.python_version(), workers=1, generated=True,
                  sources={p.name: digest(p) for p in sorted(CASE.iterdir()) if p.is_file()},
                  jq_only=args.jq_only, repeats=args.repeat)
    if runner:
        report.update(sdk=success(invoke(["dotnet", "--version"])).decode().strip(),
                      prebuilt=bool(args.bin),
                      runner_dlls={p.name: digest(p) for p in sorted(runner.parent.glob("*.dll"))},
                      plans={mode: digest(work / f"{mode}.json") for mode in MODES})
    if args.check:
        report["controls"] = controls(work, runner)
    report["empty_controls"] = list(sweep(work, runner, 0, 0, args.repeat))
    report["cases"] = [case for rows in (4096, 262144) for rate in (1, 90)
                       for case in sweep(work, runner, rows, rate, args.repeat)]
    out = work / "evidence.json"
    out.write_text(json.dumps(report, indent=2) + "\n")
    print("PASS", out)


if __name__ == "__main__":
    main()
