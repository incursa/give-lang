# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""CPU, checked reader, real Metal and independent integer oracles on one source."""
import json
from pathlib import Path
import runpy
import shutil
import signal
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]
NUM = ROOT / "Experiments/NumericHost"
HOST = ROOT / "Experiments/MetalHost"
TOOL = HOST / "bin/Release/net10.0/MetalHost.dll"
READER = NUM / "bin/Release/net10.0/GiveApp.dll"
EXAMPLES = NUM / "examples"
LEARN = ROOT / "examples/learn"


def call(*cmd, data="", failure=None):
    p = subprocess.run(cmd, input=data, capture_output=True, text=True, cwd=ROOT, timeout=90)
    if failure is None:
        if p.returncode:
            raise RuntimeError(f"{cmd} failed: {p.stdout[:300]} {p.stderr[:800]}")
    elif not p.returncode or p.stdout or failure not in p.stderr:
        raise RuntimeError(f"Expected refusal {failure} without output: {p}")
    return p


def require(condition, reason):
    if not condition:
        raise RuntimeError(reason)


def source(folder, name, code):
    path = folder / (name + ".gv")
    path.write_text("namespace Test;\n" + code)
    Path(str(path) + ".json").write_text(json.dumps({"schema": "give.project.v3", "source": path.name}))
    return path


def representable(row, types):
    # This command rejects malformed CSV before either backend runs. Check
    # declared-width violations that are representable in the wire cells.
    cells = row.split(",")
    return len(cells) == len(types) and all(
        v.isascii() and len(v) <= 21 and v.lstrip("+-").isdigit() and
        (0 <= int(v) < 2**64 if t == "ulong" else -(2**63) <= int(v) < 2**63)
        for v, t in zip(cells, types))


def check(folder):
    numeric = runpy.run_path(str(NUM / "check.py"))
    primitives = runpy.run_path(str(NUM / "primitives.py"))
    total = projects = 0

    def compare(path, rows):
        nonlocal total, projects
        raw, expected = zip(*rows)
        data = "\r\n".join(raw) + "\n"
        gpu = call("dotnet", TOOL, "compare", path, data=data)
        require("Metal device=" in gpu.stderr and f"completed={(len(raw)+4095)//4096}\n" in gpu.stderr
                and f"CIL and Metal matched rows={len(raw)}" in gpu.stderr, gpu.stderr)
        plan = folder / "plan.json"
        plan.write_text(call("dotnet", TOOL.parent / "Monad.Library.dll", "project-plan", path).stdout)
        checked = call("dotnet", READER, plan, data=data)
        for name, result in [("CPU/GPU", gpu), ("checked", checked)]:
            lines = result.stdout.splitlines()
            require(len(lines) == len(expected), f"{path} {name} length {len(lines)}")
            for row, actual, want in zip(raw, lines, expected):
                require(actual == want, f"{path} {name} {row}: {actual} != {want}")
        total += len(raw)
        projects += 1

    def generated(name, code, rows, types, output):
        compare(source(folder, name, code), [r for r in rows if representable(r[0], types)])

    for name, width in [("Quote", 4), ("Dispatch", 5), ("Restock", 6)]:
        compare(EXAMPLES / (name + ".gv"), [pair[:2] for pair in numeric[name.lower() + "_cases"]()
                                             if representable(pair[0], ["long"] * width)])
    compare(EXAMPLES / "Fares.gv", [("0,1,2,0", "0,20"), ("1,1,1,0", "0,130"),
            ("1,2,1,0", "3,0"), ("1,-1,0,0", "0,0"), ("1,-1,1,2", "5,0"), ("0,0,-3,0", "4,0")])
    compare(LEARN / "First.gv", [(str(i), f"0,{i*6}") for i in range(-2048, 2049)])
    compare(LEARN / "Orders.gv", [(str(i), f"0,{5*(i*(i+1)//2-1) if i>0 else 0}") for i in range(-1, 34)])
    compare(source(folder, "Nullary", "public int main() { return 42; }"), [("", "0,42")])
    counts = source(folder, "Bits", """public int main(ulong word) {
        var n = 0;
        for (var i = 0; i < 64; i++) { n = n + (int)word[i]; }
        return n;
    }""")
    compare(counts, [(str(n), f"0,{n.bit_count()}") for n in (0, 1, 2**63, 2**64-1, 0xabababababababab)])
    require("popcount(" in call("dotnet", TOOL, "msl", counts).stdout, "missing bit reduction")
    # A report reads several distinct projections of the same time series.
    # An empty report never asks for it. Only the fourth column needs
    # the divisor. All four fields have one producer inside each depot.
    report = source(folder, "Report", """
    public record Request { int days; int columns; int capacity; }

    public long main(Request request) {
        var sum=0L;
        for(var depot=0;depot<2;depot++){
            var pallets=0; var boxes=0; var returns=0; var loads=0;
            for(var day=0;day<request.days;day++){
                pallets+=1+depot;
                boxes+=2;
                returns+=day%2;
                loads=boxes/request.capacity;
            }
            for(var column=0;column<request.columns;column++){
                var totals=if(column==0){pallets}else{boxes};
                var handling=if(column==2){returns}else{loads};
                sum+=Widen(if(column<2){totals}else{handling});
            }
        }
        return sum;
    }""")
    shader = call("dotnet", TOOL, "msl", report).stdout
    require(shader.count("remaining--") == 3, "one visit site per report loop")

    def expected(days, columns, capacity):
        if days and columns == 4 and not capacity:
            return "2,0"
        totals = [3 * days, 4 * days, 2 * (days // 2), 2 * (2 * days // capacity) if capacity else 0]
        return f"0,{sum(totals[:columns])}"

    compare(report, [(f"{d},{c},{s}", expected(d, c, s)) for d in (0, 1, 2, 3, 17, 130)
                     for c in range(5) for s in (0, 1, 3, 16)])
    # At four columns, 2 * (one outer visit + days + 4) visits.
    # An unselected producer must not take any of this allowance.
    exact = 32763
    data = f"{exact},4,2\n{exact+1},4,2\n65537,0,0\n"
    result = call("dotnet", TOOL, "auto", report, data=data)
    require("CPU fallback rows=1" in result.stderr and
            result.stdout.splitlines() == [expected(exact, 4, 2), expected(exact+1, 4, 2), "0,0"],
            "report charged duplicate or dormant work")
    for group in ("words", "conversions", "nested"):
        primitives[group](generated)
    print(f"PASS {total} rows on {projects} programs, checked / CIL / Metal / integer oracle")


def check_policy(folder):
    host = ("dotnet", TOOL)
    restock = EXAMPLES / "Restock.gv"
    data = "6,4,1,10,3,1\n2,-1,0,10,0,1\n2,-1,0,10,0,0\n"
    expected = "0,130\n2,0\n4,0\n"
    for mode in ("gpu", "cpu", "auto"):
        result = call(*host, mode, restock, data=data)
        require(result.stdout == expected and ("Metal device=" in result.stderr) == (mode != "cpu"), result)
        if mode == "auto":
            require("CIL rows=0" in result.stderr, "Give failures triggered fallback")
    call(*host, "auto", LEARN / "Hello.gv", failure="pure numeric scalar")
    for size in (16384, 16385):
        table = source(folder, "Large", 'private const bytes data = Unhex("' + 'ab'*size +
                       '");\npublic int main(int n) { return data[n]; }')
        p = call(*host, "auto", table, data="2\n")
        require(p.stdout == "0,171\n" and f"CIL rows={int(size > 16384)}" in p.stderr, p)
    call(*host, "gpu", table, data="2\n", failure="16 KiB")
    for text in ("", "1,2\n", "3\0\n", "3\n" + "1"*2049, "1\n"*65537):
        call(*host, "auto", LEARN / "First.gv", data=text, failure="")
    mixed = "65536\n65537\n1\n"
    for mode in ("gpu", "compare"):
        call(*host, mode, LEARN / "Savings.gv", data=mixed, failure="exceeded the Metal limit")
    p = call(*host, "auto", LEARN / "Savings.gv", data=mixed)
    require(p.stdout == "0,327680\n0,327685\n0,5\n" and "CPU fallback rows=1" in p.stderr, p)

    # An isolated, relocated tool with no bridge, then a fake failing driver.
    # No environment override or injection point in the shipping path.
    copy = folder / "No accelerator"
    shutil.copytree(TOOL.parent, copy, ignore=shutil.ignore_patterns("*.dylib"))
    other = ("dotnet", copy / TOOL.name)
    fail = call(*other, "auto", restock, data=data)
    require(fail.stdout == expected and "Metal unavailable" in fail.stderr, fail)
    call(*other, "gpu", restock, data=data, failure="libGiveMetal")
    direct = HOST.parent / "ArrayFusionChecks/Direct.gv"
    raw = folder / "ages"
    raw.write_bytes(bytes([11, 12, 13]))
    fail = call(*other, "auto", "--bytes", direct, raw)
    require(fail.stdout == "0,132\n" and "Using CPU." in fail.stderr, fail)
    call(*other, "gpu", "--bytes", direct, raw, failure="libGiveMetal")
    stencil = direct.with_name("Edges.gv")
    fallback = call(*other, "auto", "--bytes", stencil, raw)
    require(fallback.stdout == "0,AAAA\n" and "Using CPU." in fallback.stderr, fallback)
    call(*other, "gpu", "--bytes", stencil, raw, failure="libGiveMetal")
    stub = folder / "driver.c"
    stub.write_text("""
        #include <signal.h>
        int *give_loop_open(const char *s, unsigned n, int transform) {
            static int token;
            return &token;
        }
        void give_loop_close(int *p) {}
        int give_loop_run(int *p, unsigned char *in, unsigned char *out, unsigned n, int *result, double *timing) {
            *timing = 0;
            result[0] = n == 2 ? 3 : 0;
            result[1] = 999;
            return n == 3;
        }
        #include <unistd.h>
        int give_dispatch(const char *src, const long *rows, unsigned width, long *out, unsigned count) {
            if (count == 4) {
                for (unsigned i = 0; i < count; i++) { out[2*i] = 0; out[2*i+1] = 6; }
                raise(SIGINT);
                sleep(1);
                return 0;
            }
            out[0] = 0; out[1] = 999;
            if (count == 2) out[2] = -1;
            return count > 2;
        }
    """)
    call("xcrun", "clang", "-dynamiclib", stub, "-o", copy / "libGiveMetal.dylib")
    # A cold one-off never opens the driver. Strict modes still validate it.
    fail = call(*other, "auto", "--bytes", direct, raw)
    require(fail.stdout == "0,132\n" and "Using CPU." in fail.stderr, fail)
    call(*other, "gpu", "--bytes", direct, raw, failure="dispatch failed")
    raw.write_bytes(bytes([12, 13]))
    call(*other, "gpu", "--bytes", direct, raw, failure="Invalid reduction status")
    raw.write_bytes(bytes([12]))
    call(*other, "compare", "--bytes", direct, raw, failure="disagree")
    fail = call(*other, "auto", restock, data=data)
    require(fail.stdout == expected and "Discarding" in fail.stderr, fail)
    call(*other, "gpu", restock, data=data, failure="Metal dispatch failed")
    call(*other, "auto", LEARN / "First.gv", data="1\n2\n", failure="Invalid Metal output")
    call(*other, "compare", LEARN / "First.gv", data="1\n", failure="disagreed")
    canceled = call(*other, "auto", LEARN / "First.gv", data="1\n"*4, failure="")
    require(canceled.returncode in (-signal.SIGINT, 130) and "CIL" not in canceled.stderr, canceled)
    with subprocess.Popen([*host, "auto", LEARN / "First.gv"], cwd=ROOT, stdin=subprocess.PIPE,
                          stdout=subprocess.PIPE, stderr=subprocess.PIPE) as output:
        output.stdin.write(b"1\n"*65536)
        output.stdin.close()
        require(output.stdout.readline() == b"0,6\n", "expected first visible row")
        output.stdout.close()
        require(output.wait(timeout=20) == 1, "broken output reported success")
        errors = output.stderr.read()
        require(b"Console write failed" in errors and b"CIL rows=0" in errors, errors)
    print("PASS strict targets, host refusal, mixed visit budgets, unavailable bridge, partial dispatch, disagreement, interrupt and broken pipe")


if __name__ == "__main__":
    for project in (HOST, NUM):
        call("dotnet", "build", project, "-c", "Release", "-m:1", "-nr:false", "-v:q", "-p:GiveDeviceMode=compare")
    with tempfile.TemporaryDirectory(prefix="give metal ") as tmp:
        check(Path(tmp))
        check_policy(Path(tmp))
