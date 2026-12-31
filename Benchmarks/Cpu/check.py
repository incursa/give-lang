"""Black-box checks. Each invocation calibrates in its own .NET process."""
import json
import statistics
import subprocess
from pathlib import Path

PROJECT = Path(__file__).resolve().parent
DLL = PROJECT / "bin/Release/net10.0/Cpu.dll"
HEAVY = 8_000_000
SEEDS = [123456789, 987654321]


def oracle(rounds):
    # Independently computed unsigned lanes at the full workload. Check the
    # short cases with unbounded integers and an explicit mask at each shift.
    def mix(seed):
        x = seed
        for _ in range(rounds):
            x ^= (x << 13) & 0xffffffff
            x ^= x >> 17
            x ^= (x << 5) & 0xffffffff
        return x

    lanes = [2190678960, 728102442] if rounds == HEAVY else map(mix, SEEDS)
    return sum(lanes) & 0xffffffff


def check_samples(report):
    samples = report["samples"]
    assert len(samples) == 3
    for sample in samples:
        for key in ("wallMs", "cpuMs", "allocatedBytes", "gc0", "gc1", "gc2", "poolThreadCount"):
            assert sample[key] >= 0
        assert sample["threadCount"] >= 1
    for prop, summary in (("wallMs", "medianWallMs"), ("cpuMs", "medianCpuMs")):
        assert report[summary] == statistics.median(s[prop] for s in samples)


def check(variant, rounds=HEAVY, workers=2, trace=True):
    cmd = ["dotnet", DLL, "--repeat", "3", "--variant", variant,
           "--workers", str(workers), "--rounds", str(rounds)]
    if trace:
        cmd.append("--trace")
    report = json.loads(subprocess.check_output(cmd, timeout=30))
    assert report["schema"] == "monadsharp.cpu-a.v1"
    assert [report["left"], report["right"]] == SEEDS
    assert [report["variant"], report["rounds"], report["workers"]] == [variant, rounds, workers]
    assert report["checksum"] == oracle(0 if variant == "add" else rounds)
    check_samples(report)

    probe = report["probe"]
    spans = probe["intervals"]
    expected_seeds = {"add": [], "fused": [None]}.get(variant, SEEDS)
    assert [i["seed"] for i in spans] == expected_seeds
    assert all(0 <= i["startNs"] <= i["endNs"] for i in spans)
    assert len({i["thread"] for i in spans}) == probe["distinctThreads"]
    overlap = 0 if len(spans) < 2 else max(0, min(i["endNs"] for i in spans) - max(i["startNs"] for i in spans))
    assert overlap == probe["overlapNs"]
    assert probe["peak"] == (2 if overlap else int(bool(spans)))
    if variant in ("auto", "parallel") and rounds == HEAVY and workers > 1:
        # Admission is a synchronization property. CPU time and speedup depend on host load.
        assert probe["gatePassed"] is True
    else:
        assert probe["gatePassed"] is None
        assert not overlap

    if not trace:
        assert report["trace"] is None
        return
    recording = report["trace"]
    check_samples(recording)
    events = recording["events"]
    if variant != "auto":
        assert not events
        return
    assert [e["sequence"] for e in events] == list(range(1, 13))
    reason = "one-worker" if workers == 1 else "parallel" if rounds == HEAVY else "below-grain"
    for index in range(0, len(events), 4):
        batch = events[index:index + 4]
        assert all(e["export"] == "Pair" and e["reason"] == reason for e in batch)
        for slot in (4, 5):
            start, end = [e for e in batch if e["slot"] == slot]
            assert [start["phase"], end["phase"]] == ["start", "end"]
            assert 0 <= start["nanoseconds"] <= end["nanoseconds"]
            assert start["thread"] == end["thread"]


def main():
    subprocess.run(["dotnet", "build", PROJECT, "-c", "Release", "--nologo", "-v:q"], check=True)
    for variant in ("auto", "parallel", "direct", "serial", "fused", "add"):
        check(variant)
    for rounds in (0, 1, 10, 97):
        check("auto", rounds)
        check("fused", rounds)
    check("auto", workers=1)
    check("parallel", workers=1, trace=False)
    check("fused", workers=1, trace=False)
    for bad in (["--rounds", "-1"], ["--workers", "0"], ["--workers", "257"], ["--repeat", "0"],
                ["--variant", "unknown"], ["--variant"], ["--trace", "--trace"],
                ["--variant", "fused", "--variant", "parallel"]):
        result = subprocess.run(["dotnet", DLL, *bad], capture_output=True, timeout=10)
        assert result.returncode == 1 and not result.stdout and result.stderr
    print("CPU-A passed 17 workloads and 8 rejected arguments.")


if __name__ == "__main__":
    main()
