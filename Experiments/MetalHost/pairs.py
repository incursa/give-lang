# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Cross-check both fields and time the four assignments on the same Give record."""
import base64
import json
import os
from pathlib import Path
import random
import runpy
import shutil
import subprocess
import sys
import tempfile
import time

HERE = Path(__file__).resolve().parent
single = runpy.run_path(str(HERE / "placement.py"))
average, check, TOOL = (single[key] for key in ("average", "check", "TOOL"))
reference = runpy.run_path(str(HERE / "stencils.py"))["reference"]
PROGRAM = single["PROGRAMS"] / "Monitor.gv"
ENV = dict(os.environ, DOTNET_PROCESSOR_COUNT="4", DOTNET_TieredCompilation="0")
dll = Path("bin/Release/net10.0")
compiler = HERE.parent / "Library" / dll / "Monad.Library.dll"
server = HERE.parent / "RequestHost" / dll / "RequestHost.dll"


def signal(data, wide):
    if wide:
        return average(average(data))

    def smooth(xs):
        result = bytearray(len(xs))
        for i in range(1, len(xs)-1):
            result[i] = (xs[i-1]+2*xs[i]+xs[i+1])//4
        return result

    xs = smooth(smooth(data))
    changes = bytearray(len(xs))
    for i in range(2, len(xs)-3):
        changes[i] = abs(xs[i+3]-xs[i-2])
    return smooth(changes)


def files(folder, n, m):
    inputs = []
    for i, size in enumerate((n,m)):
        path = folder / f"input-{size}-{i}"
        if not path.exists():
            path.write_bytes(random.Random(184+i).randbytes(size))
        inputs.append(path)
    return inputs


def encoded(pair):
    return [base64.b64encode(v).decode() for v in pair]


def expected(inputs, wide=True, swapped=False, width=1024):
    a, b = (path.read_bytes() for path in inputs)
    result = encoded((reference(a, width)[1], signal(b, wide)))
    return result[::-1] if swapped else result


def run(mode, entry, source, inputs, rows, tool=TOOL, error=None, fault="", elapsed=None):
    args = ["dotnet", tool, mode, "--pair", entry, source, *inputs]
    # Stream large records from a finite temporary file. Validate the prefix
    # as well as the exit code in the intentional device corruption tests.
    with tempfile.TemporaryFile() as sink:
        start = time.perf_counter()
        r = subprocess.run(args, stdin=subprocess.DEVNULL, stdout=sink, stderr=subprocess.PIPE,
                           env=dict(ENV, TEST_FAULT=fault), timeout=90)
        if elapsed is not None:
            elapsed.append(time.perf_counter()-start)
        log = r.stderr.decode()
        check(r.returncode == (1 if error else 0) and (not error or error in log), log)
        sink.seek(0)
        for i, row in enumerate(rows):
            check(sink.readline() == ("0,"+",".join(row)+"\n").encode(), f"{entry} row {i}: {log}")
        check(not sink.read(1), "unexpected or partial record")
        return log


def original(folder, entry, source, inputs, want):
    package = folder / "record.json"
    package.write_bytes(subprocess.check_output(
        ["dotnet", compiler, "package", "--record-entry", entry, source], timeout=20))
    request = dict(id="pair", entry=entry, args=encoded([p.read_bytes() for p in inputs]))
    for args in (["--checked"], ["--workers", "2"]):
        answer = json.loads(subprocess.check_output(["dotnet", server, "--serve", package, *args],
                            input=json.dumps(request).encode(), timeout=20))
        check(answer["failure"] is None and answer["calls"] == [], str(answer))
        check(answer["value"]["fields"] == dict(zip(("image","signal"), want)), str(answer))


def controls(folder, cpu_only):
    mode = "cpu" if cpu_only else "compare"
    source = folder / "Other.gv"
    small = PROGRAM.read_text().replace("Width = 1024", "Width = 19").replace("Monitor", "Other")
    source.write_text(small.replace("ProcessSignal", "Dispatch"))
    for wide in (True, False):
        entry = "Other.Trend" if wide else "Other.main"
        for sizes in [(0, 0), (1, 127), (39,128), (267,180), (6539,9017)]:
            inputs = files(folder, *sizes)
            want = expected(inputs, wide, width=19)
            run(mode, entry, source, inputs, [want])
            if sizes == (267,180):
                original(folder, entry, source, inputs, want)
    for before, after in [("public Report main", "public serial Report main"),
                          ("ProcessSignal(samples)", "ProcessSignal(outline)"),
                          ("ProcessSignal(samples)", "ProcessSignal(pixels)"),
                          ("Report(outline, pulse)", "Report(outline, outline)")]:
        source.write_text(small.replace(before, after))
        log = run("auto", "Other.main", source, inputs, [], error="GV3010")
        check("Metal device=" not in log, log)
    inputs = files(folder, 65536, 524288)
    want = expected(inputs)
    entry = "Monitor.Trend"
    copy = folder / "isolated"
    shutil.copytree(TOOL.parent, copy, ignore=shutil.ignore_patterns("*.dylib"))
    tool = copy / TOOL.name
    log = run("auto", entry, PROGRAM, inputs*48, [want]*48, tool)
    check("lastChoice=Cpu" in log and "Metal device=" not in log, log)
    if cpu_only:
        return
    run("gpu", entry, PROGRAM, inputs, [], tool, error="libGiveMetal")
    # Test double only in the isolated copy. Track whether an outstanding
    # command gets drained on a peer submission or completion failure.
    stub = folder / "failure.c"
    stub.write_text("""
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
static int calls;
static int test(const char *s) { return !strcmp(getenv("TEST_FAULT"),s); }
void *give_neighborhood_open(const char *src,int n,int i,int k) { return calloc(1,sizeof(int)); }
void give_loop_close(int *p) { if (*p) fprintf(stderr,"drained\\n"); free(p); }
double give_host_time(void) { return 0; }
int give_loop_begin(int *p,unsigned char *in,int n) {
    if (++calls==2 && test("submit")) return 1;
    *p=1;
    return 0;
}
int give_loop_finish(int *p,unsigned char *out,int n,int *result,double *start,double *end) {
    *p=0;
    if (test("finish")) return 1;
    result[0]=test("status");
    memset(out,0,n);
    return 0;
}
""")
    subprocess.run(["xcrun","clang","-dynamiclib",stub,"-o",copy/"libGiveMetal.dylib"],check=True,timeout=20)
    for fault in ("submit", "finish"):
        log = run("auto",entry,PROGRAM,inputs*48,[want]*48,tool,fault=fault)
        check(log.count("drained") == 1 and "Metal disabled" in log, log)
    for fault, error in [("wrong","disagree"), ("status","Unexpected failure")]:
        run("auto",entry,PROGRAM,inputs*48,[want]*24,tool,error,fault)


def streams(folder, measure=False):
    pair = files(folder, 1048576, 524288)
    small = files(folder, 8192, 8192)
    # Include a different signal at the same length, after any calibration.
    reverse = folder / "reverse"
    reverse.write_bytes(pair[1].read_bytes()[::-1])
    changed = [pair[0], reverse]
    copy = folder / "cpu"
    if measure:
        shutil.copytree(TOOL.parent, copy, ignore=shutil.ignore_patterns("*.dylib"))
    swapped = folder / "Swapped.gv"
    swapped.write_text(PROGRAM.read_text().replace("Report(outline, trend)", "Report(trend, outline)"))
    answer = expected(pair)
    other = expected(small)
    different = [answer[0], base64.b64encode(signal(reverse.read_bytes(), True)).decode()]
    for program, flip in ((PROGRAM, False), (swapped, True)):
        want, alt = (answer[::-1], other[::-1]) if flip else (answer, other)
        run("compare","Monitor.Trend",program,pair,[want])
        # A repeated cheap shape comes first. It cannot claim all calibration
        # opportunities. Vary the final full-size signal without changing sizes.
        inputs = (small+pair)*71+small+changed
        rows = [alt,want]*71+[alt,different[::-1] if flip else different]
        elapsed = []
        logs = {}
        tools = [TOOL, copy/TOOL.name] if measure else [TOOL]
        if flip:
            tools.reverse()
        for tool in tools:
            logs[tool] = run("auto","Monitor.Trend",program,inputs,rows,tool,elapsed=elapsed)
        log = logs[TOOL]
        check("Pair bytes=(8192, 8192)" in log and "Pair bytes=(1048576, 524288)" in log, log)
        print(program.name, log.strip(), file=sys.stderr)
        yield dict(program=program.name, decisions=log.splitlines(), pairs=len(rows),
                   seconds={("automatic" if t==TOOL else "withoutBridge"): v for t,v in zip(tools,elapsed)})


def bench(folder):
    cases = [("main",1024,1024), ("Trend",1024,512), ("Trend",8,8)]
    for trial in range(3):
        for entry, a, b in cases[trial:]+cases[:trial]:
            inputs = files(folder, a*1024, b*1024)
            p = subprocess.run(["dotnet", TOOL, "bench", "--pair", "Monitor."+entry, PROGRAM, *inputs],
                               capture_output=True, env=ENV, check=True, timeout=45)
            data = json.loads(p.stdout)
            check(len(data["measurements"]) == 4 and all(len(m["wallUs"]) == 31
                  for m in data["measurements"]), "incomplete timing")
            yield dict(trial=trial+1,entry=entry,device=p.stderr.decode().splitlines(),**data)


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="give-pair-") as root:
        folder = Path(root)
        if sys.argv[1:] == ["--bench"]:
            print(json.dumps(dict(processors=4, tieredCompilation=False,
                                  timings=list(bench(folder)), automatic=list(streams(folder, True))), indent=2))
        elif sys.argv[1:] in ([], ["--cpu-only"]):
            controls(folder, len(sys.argv)>1)
            if len(sys.argv)==1:
                list(streams(folder))
            print("Paired outputs, independent references and placement controls passed.")
        else:
            sys.exit("usage: pairs.py [--cpu-only|--bench]")
