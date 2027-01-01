# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Measure worker ceilings and whole-process CPU use on the same full input."""
import csv
import os
from pathlib import Path
import resource
import statistics
import subprocess
import time

env = dict(os.environ, DOTNET_TieredCompilation="0", DOTNET_EnableDiagnostics="0")
env.pop("DOTNET_PROCESSOR_COUNT", None)
inputs = sorted(Path("input").glob("*"))
modes = {"jit": ["dotnet", "jit/GiveBatch.dll"], "aot": ["./aot/GiveBatch"]}
arms = [(backend, cap) for cap in (1, 2, 3, 0) for backend in modes]


def cpu_seconds():
    usage = resource.getrusage(resource.RUSAGE_CHILDREN)
    return usage.ru_utime + usage.ru_stime


def measure(backend, cap):
    before = cpu_seconds()
    start = time.monotonic()
    stdout = subprocess.check_output([*modes[backend], str(cap), "-", *inputs],
                                     env=env, timeout=20, text=True)
    wall = time.monotonic() - start
    cpu = cpu_seconds() - before
    elapsed = []
    for line in stdout.splitlines():
        _, digest, ticks, freq, _, *chunks = map(int, line.strip(",").split(","))
        assert digest == 4667030636082247010 and sum(chunks[3::4]) == 4175116
        elapsed.append(ticks * 1000 / freq)
    assert len(elapsed) == 5
    return statistics.median(elapsed), cpu, wall, cpu/wall


times = {arm: [] for arm in arms}
with open("scaling.csv", "w", newline="") as output:
    log = csv.writer(output)
    log.writerow(["trial", "backend", "limit", "median_ms", "cpu_s", "wall_s", "cpu_per_wall"])
    for i in range(len(arms)):
        for arm in arms[i:] + arms[:i]:
            result = measure(*arm)
            log.writerow([i, *arm, *result])
            times[arm].append(result)
for arm, series in times.items():
    print(*arm, "median ms", statistics.median(r[0] for r in series),
          "process CPU/wall", statistics.median(r[3] for r in series))
