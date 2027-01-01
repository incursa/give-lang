# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise grouped scheduling, extent changes, reuse and failed trials.

Run after the Release MetalHost build. Use --cpu-only without a Metal bridge.
No selection depends on a machine-specific benchmark threshold in this test.
"""
import base64
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
TOOL = HERE / "bin/Release/net10.0/MetalHost.dll"
SOURCE = HERE.parent / "ArrayFusionChecks/Assets.gv"


def output(rows):
    values = [[0, 0, 0, 0] for _ in range(1024)]
    for k, units, price in rows:
        group = values[k % 1024]
        value = units % 32 * price
        for _ in range(12):
            value = (97 * value + 50) // 100
        group[0] += 1
        group[1] += units % 32
        group[2] += value
        group[3] = max(group[3], value)
    return b"0," + base64.b64encode(b"".join(struct.pack("<4i", *v) for v in values)) + b"\n"


def execute(tool, mode, paths, fault="", processors=None):
    env = dict(os.environ, GIVE_PLACEMENT_CACHE="off", GROUP_FAULT=fault)
    if processors:
        env["DOTNET_PROCESSOR_COUNT"] = str(processors)
    return subprocess.run(["dotnet", tool, mode, "--bytes", SOURCE, *paths],
                          capture_output=True, timeout=60, env=env)


def controls(root):
    isolated = root / "isolated"
    isolated.mkdir()
    for item in TOOL.parent.iterdir():
        if item.suffix in (".dll", ".json"):
            shutil.copyfile(item, isolated / item.name)
    bare = isolated / TOOL.name
    cases = {}
    for count in [0, 1, 31, 32, 33, 127, 128, 129, 1025]:
        # Repeated leader interspersed with distinct keys. Test partial
        # SIMD groups and maximum contributions from every valid lane.
        rows = [(i if i % 5 == 1 else 1023, 255, 255) for i in range(count)]
        source = root / str(count)
        source.write_bytes(b"".join(struct.pack(">HBB", *r) for r in rows))
        cases[source] = output(rows)
    bad = root / "partial"
    bad.write_bytes(b"123")
    cases[bad] = b"4,\n"
    paths = list(cases) * 3
    expected = b"".join(cases[x] for x in paths)
    p = execute(bare, "auto", paths)
    assert p.returncode == 0 and p.stdout == expected and b"Metal unavailable" in p.stderr
    for mode in ("compare", "gpu", "bench"):
        p = execute(bare, mode, [paths[-2]])
        assert p.returncode == 1 and not p.stdout and b"Metal" in p.stderr
    p = execute(TOOL, "auto", paths)
    assert not p.returncode and p.stdout == expected and b"checkedTrials=0" in p.stderr
    if "--cpu-only" in sys.argv:
        return
    for source, want in cases.items():
        p = execute(TOOL, "compare", [source])
        assert not p.returncode and p.stdout == want, p.stderr
    p = execute(TOOL, "bench", [paths[-2]])
    assert not p.returncode, p.stderr
    cost = json.loads(p.stdout)
    assert cost["setupUs"] > 0 and cost["firstUs"] > 0
    for field in ("cpu", "metal", "staging", "consecutive", "consecutiveDevice", "consecutiveStaging"):
        row = cost["microseconds"][field]
        assert len(row) == cost["rounds"] and min(row) >= 0
    # Reuse the same buffers for alternating inputs. No stale table,
    # counters or encoded bytes may leak across successful calls.
    a, b = root / "all", root / "none"
    n = 262144
    a.write_bytes(b"\xff" * (4*n))
    b.write_bytes(bytes(4*n))
    hot = output([(65535, 255, 255)] * n)
    zero = output([(0, 0, 0)] * n)
    p = execute(TOOL, "auto", [a, b]*120, processors=1)
    assert not p.returncode and p.stdout == (hot + zero)*120, p.stderr
    faults(root, bare, b, zero)


def faults(root, tool, data, expected):
    # In a private copy only. Zero rows of data values give exactly one
    # nonzero cell, the number of records in group zero.
    stub = root / "grouped.c"
    stub.write_text(r"""
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
static int calls;
int give_grouped_open(const char *src, unsigned bytes, unsigned rows, unsigned groups,
                      unsigned cells, unsigned encoded, void **handle) {
    if (bytes!=1048576 || rows!=262144 || groups!=1024 || cells!=4096 || encoded!=16384) return 2;
    fprintf(stderr,"group-open\n");
    *handle = &calls;
    return 0;
}
int give_grouped_run(void *h, const void *in, unsigned n, int *table, unsigned cells,
                     unsigned char *out, unsigned bytes, double *device, double *copies) {
    ++calls;
    *device = *copies = 0;
    memset(table,0,4*cells);
    table[0] = 262144;
    memcpy(out,table,bytes);
    switch (getenv("GROUP_FAULT")[0]) {
        case 'l': if (calls == 9) { out[0] = 1; return 1; } break;
        case 'd': return 1;
        case 's': return 2;
        case 'b': table[0]++; break;
        case 'w': out[0]++; break;
    }
    return 0;
}
void give_grouped_close(void *h) { fprintf(stderr,"group-close\n"); }
""")
    subprocess.run(["xcrun", "clang", "-dynamiclib", stub, "-o", tool.parent / "libGiveMetal.dylib"],
                   check=True, timeout=30)
    for fault, error in [("dispatch", None), ("lost", None), ("status", b"validation"),
                         ("bounds", b"bounds"), ("wrong", b"disagree")]:
        p = execute(tool, "auto", [data]*256, fault, processors=1)
        assert p.stderr.count(b"group-open") == p.stderr.count(b"group-close") == 1, p.stderr
        if error:
            assert p.returncode == 1 and error in p.stderr and b"disabled" not in p.stderr, p.stderr
            assert p.stdout == expected * (len(p.stdout)//len(expected)) and len(p.stdout) < len(expected)*256
        else:
            assert not p.returncode and p.stdout == expected * 256 and b"disabled" in p.stderr, p.stderr
            if fault == "lost":
                assert b"choice=metal" in p.stderr and b"checkedTrials=8" in p.stderr, p.stderr


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="give-group-placement-") as work:
        controls(Path(work))
    print("PASS grouped placement, Metal=" + str("--cpu-only" not in sys.argv))
