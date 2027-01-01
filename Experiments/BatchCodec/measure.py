# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run the BVR comparison in a prepared directory, with a balanced order."""
import argparse
import csv
import json
import os
from pathlib import Path
from statistics import median
import subprocess

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--baseline", type=Path, help="prior build of the same Give package")
baseline = parser.parse_args().baseline
files = sorted(Path("input").glob("*"))
api = json.loads(Path("jit/api.json").read_text())
assert len(files) == api["inputs"]
split = api.get("partition")
env = dict(os.environ, DOTNET_TieredCompilation="0", DOTNET_EnableDiagnostics="0")
env.pop("DOTNET_PROCESSOR_COUNT", None)
expected = 4667030636082247010
arms = ["blood", "jit1", "aot1", "jit0", "aot0"]
if baseline is not None:
    assert (baseline/"Batch.json").read_bytes() == Path("Batch.json").read_bytes()
    assert (baseline/"expected.bin").read_bytes() == Path("expected.bin").read_bytes()
    arms += ["prior-" + arm for arm in arms[1:]]
values = {name: [] for name in arms}
peaks = {name: [] for name in arms}


def run(name, trial, rank):
    if name == "blood":
        row = subprocess.check_output(["./bvr_blood", "--only", "wire_varint_codec"],
                                      text=True, timeout=20).split()
        assert row[:3] == ["ROW", "wire_varint_codec", str(expected)] and int(row[3]) > 0
        log.writerow([trial, rank, name, "median5", row[3], row[5], row[2], "", "", ""])
        return int(row[3])
    base = baseline if name.startswith("prior-") else Path(".")
    exe = (["dotnet", base/"jit/GiveBatch.dll"] if name.removeprefix("prior-").startswith("jit")
           else [base/"aot/GiveBatch"])
    output = subprocess.check_output([*exe, name[-1], "-", *files], env=env, text=True, timeout=20)
    times = []
    for line in output.splitlines():
        sample, digest, ticks, freq, allocation, *pages = map(int, line.strip(",").split(","))
        assert digest == expected and len(pages) % 4 == 0
        if split:
            assert 1 < len(pages)//4 <= split["maxTasks"]
        else:
            assert len(pages)//4 == len(files)
        assert sum(pages[3::4]) == 4175116
        changes = []
        for worker, begin, end, size in zip(*[pages[i::4] for i in range(4)]):
            assert begin < end and size > 0
            changes += [(begin, 1, worker), (end, -1, worker)]
        active = set()
        peak = 0
        for _, delta, worker in sorted(changes):
            if delta < 0:
                active.remove(worker)
            else:
                assert worker not in active
                active.add(worker)
                peak = max(peak, len(active))
        assert not active and 1 <= peak <= (1 if name.endswith("1") else 4)
        peaks[name].append(peak)
        ns = round(ticks * 1e9 / freq)
        times.append(ns)
        log.writerow([trial, rank, name, sample, ns, allocation, digest, peak, freq, json.dumps(pages)])
    assert len(times) == 5
    return median(times)


with open("times.csv", "w", newline="") as output:
    log = csv.writer(output)
    log.writerow(["round","position","arm","sample","ns","allocation_counter","checksum",
                  "peak_active_threads","ticks_per_second","page_thread_start_end_size"])
    # Each arm runs in each position four times. Also reverse every order.
    orders = [arms[i:] + arms[:i] for i in range(len(arms))]
    for trial, order in enumerate((orders + [list(reversed(x)) for x in orders])*2):
        for rank, arm in enumerate(order):
            values[arm].append(run(arm, trial, rank))
        output.flush()
for arm, times in values.items():
    print(arm, min(times), median(times), max(times), "peak counts",
          {n:peaks[arm].count(n) for n in sorted(set(peaks[arm]))})
for a,b in [("jit1","blood"), ("aot1","blood"), ("jit0","blood"), ("aot0","blood"),
            ("jit0","jit1"), ("aot0","aot1"), ("jit0","aot0")]:
    print(a, "vs", b, "lower", sum(x < y for x,y in zip(values[a],values[b])),
          "ratio", median(values[a])/median(values[b]))
