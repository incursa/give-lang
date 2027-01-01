# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Verify the source graph against real retained execution and independent arithmetic."""
import base64
import json
import math
from pathlib import Path
import random
import runpy
import shutil
import statistics
import subprocess
import sys
import tempfile
import threading

shared = runpy.run_path(str(Path(__file__).with_name("pairs.py")))
ENV, TOOL, PROGRAM, compiler, server, check, average, reference = (
    shared[k] for k in ("ENV","TOOL","PROGRAM","compiler","server","check","average","reference"))
ENTRY = "Monitor.Inspect"


def inputs(folder, sizes, seed=990):
    paths = []
    for i,n in enumerate(sizes):
        p = folder / f"{seed+i}-{n}"
        if not p.exists():
            p.write_bytes(random.Random(seed+i).randbytes(n))
        paths.append(p)
    return paths


def line(*fields):
    return b"0," + b",".join(map(base64.b64encode,fields)) + b"\n"


def inspect(paths, width=1024):
    pixels, samples, secondary = (p.read_bytes() for p in paths)
    blur, outline, _ = reference(pixels,width)

    def smooth(x):
        out = bytearray(len(x))
        for i in range(1,len(x)-1):
            out[i] = (x[i-1]+2*x[i]+x[i+1])//4
        return out

    def changes(x):
        out = bytearray(len(x))
        for i in range(2,len(x)-3):
            out[i] = abs(x[i-2]-x[i+3])
        return out

    baseline = average(samples)
    return line(smooth(outline+changes(secondary)), changes(baseline)+smooth(blur), average(baseline))


def invoke(mode, paths=(), entry=ENTRY, source=PROGRAM, tool=TOOL, error=None):
    p = subprocess.run(["dotnet",tool,mode,"--graph",entry,source,*paths],
                       env=ENV,capture_output=True,timeout=60)
    log = p.stderr.decode()
    if error:
        check(p.returncode==1 and not p.stdout and error in log, log)
    else:
        check(p.returncode==0, log)
    return p.stdout, log


def stream(tool, paths, rows, entry=ENTRY, fault="", error=None):
    # Read one row at a time, including the exact prefix on device failure.
    with tempfile.TemporaryFile() as log:
        with subprocess.Popen(["dotnet",tool,"auto","--graph",entry,PROGRAM,*paths],
                              stdout=subprocess.PIPE,stderr=log,env=dict(ENV,FAULT=fault)) as p:
            timer = threading.Timer(60,p.kill)
            timer.start()
            try:
                for i,row in enumerate(rows):
                    check(p.stdout.readline()==row, f"wrong result at row {i}")
                check(not p.stdout.read(1),"partial or extra row")
                p.wait()
            finally:
                timer.cancel()
                timer.join()
                if p.poll() is None:
                    p.kill()
        log.seek(0)
        messages = log.read().decode()
        check(p.returncode==(1 if error else 0) and (not error or error in messages), messages)
        return [json.loads(l) for l in messages.splitlines() if l.startswith("{")],messages


def validate(plan, trace):
    times = {v["Slot"]:v for v in trace}
    check(len(trace)==len(times)==len(plan["nodes"]),"missing or duplicate producer")
    commands = {}
    for v in trace:
        cmd = v["Submission"]
        if v["Device"]=="CPU":
            check(cmd==v["Position"]==0 and v["GpuEndUs"] is None,"CPU in device command")
        else:
            check(cmd>0 and v["GpuEndUs"]>=v["GpuStartUs"],"bad Metal interval")
            commands.setdefault(cmd,[]).append(v)
    check(sorted(commands)==list(range(1,len(commands)+1)),"missing command")
    prior = 0
    for cmd in sorted(commands):
        members = commands[cmd]
        check(len(members)<=8 and sorted(x["Position"] for x in members)==list(range(len(members))),
              "bad encoder order")
        check(len({(x["StartUs"],x["EndUs"],x["GpuStartUs"],x["GpuEndUs"]) for x in members})==1,
              "inconsistent submission interval")
        check(prior<=members[0]["StartUs"],"overlapping submissions on a serial lane")
        prior = members[0]["EndUs"]
    for n in plan["nodes"]:
        v = times[n["slot"]]
        check(v["EndUs"]>=v["StartUs"]>=0, "bad execution interval")
        if n["operation"]=="ConcatBytes":
            check(v["Device"]=="CPU","unproved GPU merge")
        for dep in n["sources"]:
            if dep >= plan["inputs"]:
                parent = times[dep]
                if v["Submission"] and v["Submission"]==parent["Submission"]:
                    check(parent["Position"]<v["Position"],"forward edge in command")
                else:
                    check(parent["EndUs"]<=v["StartUs"],"consumer raced producer")
    return times


def transfers(plan, sizes, sample, staged=False):
    visits = validate(plan, sample["trace"])
    gpu = {i for i,v in visits.items() if v["Device"]=="Metal"}
    cpu_needs = set(plan["outputs"])
    direct = []
    for node in plan["nodes"]:
        if node["slot"] not in gpu:
            cpu_needs.update(node["sources"])
        elif not staged and node["sources"][0] in gpu:
            direct.append(node["sources"][0])
    read = gpu if staged else gpu.intersection(cpu_needs)
    reuse = sum(sizes[i] for i in direct)
    expected = dict(Uploaded=sum(sizes[i] for i in gpu)-reuse,
                    Downloaded=sum(sizes[i] for i in read), Reused=reuse,
                    DirectEdges=len(direct), Readbacks=len(read))
    check(sample["traffic"]==expected, f"expected {expected}, got {sample['traffic']}")


def original(folder, source, paths, row):
    package = folder / "model.json"
    package.write_bytes(subprocess.check_output(["dotnet",compiler,"package","--record-entry",ENTRY,source],timeout=30))
    request = dict(id="graph",entry=ENTRY,args=shared["encoded"]([p.read_bytes() for p in paths]))
    for flags in (["--checked"],["--workers","2"]):
        answer = json.loads(subprocess.check_output(["dotnet",server,"--serve",package,*flags],
                           input=json.dumps(request).encode(),timeout=30))
        check(not answer["failure"] and not answer["calls"],str(answer))
        fields = answer["value"]["fields"]
        check(("0,"+",".join(fields[k] for k in ("strip","capture","trend"))+"\n").encode()==row,
              "retained execution disagrees")


def controls(folder, cpu_only):
    mode = "cpu" if cpu_only else "compare"
    source = folder / "Example.gv"
    code = PROGRAM.read_text().replace("Width = 1024", "Width = 19")
    source.write_text(code)
    plan = json.loads(invoke("explain",source=source)[0])
    check(len(plan["nodes"])==10 and plan["outputs"]==[7,11,12],str(plan))
    for sizes in ((0,0,0),(38,127,1),(201,180,33),(3193,1159,4097)):
        paths = inputs(folder,sizes)
        expected = inspect(paths,19)
        output,log = invoke(mode,paths,source=source)
        check(output==expected,log)
        if not cpu_only:
            validate(plan,json.loads(log.splitlines()[-1])["trace"])
        if sizes[0]==201:
            original(folder,source,paths,expected)
    # Replace a join with a private helper and reorder the result slots.
    moved = code.replace('ConcatBytes(outline, right)','JoinBytes(outline, right)').replace(
        'Inspection(strip, ConcatBytes(changes, preview), trend)',
        'Inspection(trend, ConcatBytes(changes, preview), strip)')
    source.write_text(moved+'\nprivate bytes JoinBytes(bytes x, bytes y) { return ConcatBytes(x,y); }\n')
    check(invoke(mode,paths,source=source)[0]==b"0,"+b",".join(expected.rstrip().split(b",")[1:][::-1])+b"\n",
          "field order or helper identity lost")
    for old,new in [('public Inspection Inspect','public serial Inspection Inspect'),
                    ('var outline = Edges(shared);','var outline = Edges(shared); if (ByteCount(samples) == 0) { outline = shared; }'),
                    ('xs[i + 3]','xs[i + 4]')]:
        source.write_text(code.replace(old,new))
        invoke("explain",source=source,error="GV3010")
    # A single byte result, duplicate edges and a producer returned unchanged.
    source.write_text("""namespace Catalog;
private bytes Scale(bytes src) {
    var result = Utf8("");
    for (var i = 0; i < ByteCount(src); i++) {
        result = ConcatBytes(result, Byte(src[i] / 2));
    }
    return result;
}
public bytes main(bytes data, bytes more) {
    var x = Scale(data);
    var y = ConcatBytes(x,x);
    return Scale(ConcatBytes(y,more));
}
""")
    byte_entry = "Catalog.main"
    dup = json.loads(invoke("explain",entry=byte_entry,source=source)[0])
    check(dup["nodes"][1]["sources"]==[2,2],"duplicate edge lost")
    a,b = (path.read_bytes() for path in paths[:2])
    row = line(bytes(v//4 for v in a)*2+bytes(v//2 for v in b))
    check(invoke(mode,paths[:2],byte_entry,source)[0]==row,"bad repeated input")
    # The same kernels appear in generated forks, diamonds, and repeated
    # joins. Compute expectations while generating the source, independently
    # of how the compiler identifies or groups the operations.
    prelude = source.read_text().split("public bytes main")[0]
    four = inputs(folder,(47, 81, 103, 57))
    for seed in range(8):
        rng = random.Random(seed)
        values = [p.read_bytes() for p in four]
        statements = ["public bytes main(bytes v0, bytes v1, bytes v2, bytes v3) {"]
        for i in range(4, 19):
            left = i-1 if i%4 else rng.randrange(i)
            if i%3 == 0:
                right = rng.randrange(i)
                value = values[left]+values[right]
                expr = f"ConcatBytes(v{left},v{right})"
            else:
                value = bytes(v//2 for v in values[left])
                expr = f"Scale(v{left})"
            statements.append(f"    var v{i} = {expr};")
            values.append(value)
        statements.append("    return ConcatBytes(v18,ConcatBytes(v15,v9));\n}")
        source.write_text(prelude+"\n".join(statements)+"\n")
        result, log = invoke(mode,four,byte_entry,source)
        check(result==line(values[18]+values[15]+values[9]),f"generated graph {seed}")
        if not cpu_only:
            topology = json.loads(invoke("explain",entry=byte_entry,source=source)[0])
            validate(topology,json.loads(log.splitlines()[-1])["trace"])
    # A length refusal has no result. The next group can still execute.
    too_big = inputs(folder,(524288,524289,0))
    good = inputs(folder,(100,129,30))
    output,_ = invoke("auto",too_big+good)
    check(output==b"5,,,\n"+inspect(good),"bad failure or recovery")
    invoke("auto",good[:2],error="groups of 3")
    copy = folder/"fallback"
    shutil.copytree(TOOL.parent,copy,ignore=shutil.ignore_patterns("*.dylib"))
    tool = copy/TOOL.name
    stream(tool,good*44,[inspect(good)]*44)
    if cpu_only:
        return
    invoke("gpu",good,tool=tool,error="libGiveMetal")
    # With zero input every stage is zero. A test-only bridge can complete
    # calibration exactly, then lose a device while a mixed graph is active.
    stub = folder/"stub.c"
    stub.write_text(r"""
#include <time.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
static int calls;
double give_host_time(void) {return clock_gettime_nsec_np(CLOCK_UPTIME_RAW)*1e-9;}
void *give_neighborhood_open(const char *src,int n,int i,int k) {return calloc(1,1);}
void give_loop_close(void *p) {free(p);}
int give_graph_run(void *p,void *parent,unsigned char *in,int n,long ticket,int *result,double *start,double *end) {
    *end=give_host_time(); *start=*end-1e-6;
    ++calls;
    if (!strcmp(getenv("FAULT"),"child") && parent) {
        fprintf(stderr,"lost child\n");
        return 1;
    }
    return 0;
}
int give_graph_batch(const void *steps,int n,long ticket,double *start,double *end) {
    *start=*end=give_host_time();
    if (!strcmp(getenv("FAULT"),"invalid")) return -2;
    if (strcmp(getenv("FAULT"),"mixed") || n==3) {
        fprintf(stderr,"device lost (%d slots)\n",n);
        return 1;
    }
    return 0;
}
int give_graph_read(void *p,long ticket,unsigned char *out,int n,int compare) {
    if (compare) return !strcmp(getenv("FAULT"),"hidden");
    if (calls==2 && !strcmp(getenv("FAULT"),"child")) fprintf(stderr,"read parent\n");
    memset(out,0,n);
    if (!strcmp(getenv("FAULT"),"bad")) out[0]=1;
    return 0;
}
""")
    subprocess.run(["xcrun","clang","-dynamiclib",stub,"-o",copy/"libGiveMetal.dylib"],check=True,timeout=30)
    blank = folder/"blank"
    blank.write_bytes(bytes(524288))
    answer = line(blank.read_bytes(),blank.read_bytes())
    _,log = stream(tool,[blank]*128,[answer]*64,"Monitor.Trend")
    check(log.count("device lost (2 slots)")==1 and "Metal disabled" in log,log)
    stream(tool,[blank]*128,[answer]*29,"Monitor.Trend","invalid","Invalid Metal command group")
    stream(tool,[blank]*128,[answer]*29,"Monitor.Trend","bad","disagree")


    # Withhold the first producer from the host until its child fails.
    # Do not free that session until the CPU fallback has consumed its value.
    blank.write_bytes(bytes(1048576))
    answer = line(blank.read_bytes(),blank.read_bytes())
    _,log = stream(tool,[blank]*128,[answer]*128,"Monitor.Bands","child")
    check(log.count("lost child")==1 and log.count("read parent")==1,log)
    # Mixed calibration starts before the full Metal candidate. A failed
    # group must return only its seed to the scheduler and run the children
    # once on CPU. The stub cannot serve any successful grouped output.
    _,log = stream(tool,[blank]*512,[answer]*512,"Monitor.Bands","mixed")
    check(log.count("device lost (3 slots)")==1 and "Metal disabled" in log,log)
    # Correct published values cannot hide a corrupt, unmaterialized parent.
    stream(tool,[blank]*128,[answer]*29,"Monitor.Bands","hidden","disagree at graph slot 1")


def check_placement(report):
    """Recompute selection using paired timings, independent of clock speed."""
    trials = report["trials"]
    cpu = trials["Cpu"]
    decisive = all(4*max(trials[m][:2])<min(cpu[:2]) for m in ("Metal","Adaptive"))
    check(len(cpu)==(2 if decisive else 6) and report["cpuUs"]==statistics.median(cpu), "stale CPU baseline")
    eligible_modes = []
    check([c["mode"] for c in report["candidates"]]==["Metal","Adaptive"], "missing graph plan")
    for candidate in report["candidates"]:
        mode = candidate["mode"]
        times = trials[mode]
        check(len(times)==len(cpu), "incomplete comparison")
        median = statistics.median(times)
        wins = sum(t < c*0.95 for c,t in zip(cpu,times))
        saving = min(report["cpuUs"]-median, statistics.median(c-t for c,t in zip(cpu,times)))
        cost = report["extraUs"]
        calls = math.floor(cost/saving)+1 if saving>0 else None
        eligible = (wins>len(cpu)//2 and median<report["cpuUs"]*0.95 and calls is not None and
                    (report["remaining"] is None or report["remaining"]>=calls))
        check(candidate==dict(mode=mode,medianUs=median,wins=wins,savedUs=saving,
                              breakEvenCalls=calls,eligible=eligible), candidate)
        if eligible:
            eligible_modes.append(mode)
    final = report["sustained"]
    def decisive_pair(a,b):
        return (statistics.median(a)<0.95*statistics.median(b) and
                sum(x<0.95*y for x,y in zip(a,b))>len(a)//2)
    if final is not None:
        a,b = trials["Metal"],trials["Adaptive"]
        check(not decisive_pair(a,b) and not decisive_pair(b,a), "unnecessary extra trials")
        check(report["extraUs"]>=report["initialUs"] and
              all(len(final[m])==4 for m in ("Metal","Adaptive")), "invalid sustained race")
        for c in report["candidates"]:
            check(c["wins"]>len(cpu)//2 and c["medianUs"]<report["cpuUs"]*0.95 and
                  (report["remaining"] is None or c["savedUs"]*report["remaining"]>report["initialUs"]),
                  "unqualified extra trial")
    selected = min(eligible_modes,key=lambda m: statistics.median(trials[m]+(final[m] if final else [])),default="Cpu")
    check(selected==report["selected"],report)


def measurement(folder):
    plan = json.loads(invoke("explain")[0])
    cases = inputs(folder,(524288,524288,131072))
    want = inspect(cases)
    check(invoke("compare",cases)[0]==want,"full-size reference mismatch")
    runs = []
    for i in range(3):
        raw,log = invoke("bench",cases)
        data = json.loads(raw)
        check_placement(data["placement"])
        for row in data["samples"]:
            transfers(plan,data["sizes"],row)
            if row["staged"]:
                transfers(plan,data["sizes"],row["staged"],True)
        check(len(data["samples"])==63,"incomplete benchmark")
        def current(row):
            commands = row["commands"]
            if commands is None:
                return row["us"]
            a,b,c,d = commands["trials"]
            for sample in (a,b,c,d):
                transfers(plan,data["sizes"],sample)
            pair = (a,d) if commands["groupedFirst"] else (b,c)
            return statistics.mean(x["us"] for x in pair)
        summary = {mode: statistics.median(current(x) for x in data["samples"] if x["mode"]==mode)
                   for mode in ("Cpu","Metal","Adaptive")}
        print(i+1,summary,file=sys.stderr)
        runs.append(dict(**data,medians=summary,device=log.splitlines()[0]))
    small = inputs(folder,(32,127,96))
    changed = inputs(folder,(524288,524288,131072),seed=1100)
    count = 512
    rows = [inspect(small),want]*(count-1)+[inspect(small),inspect(changed)]
    logs,_ = stream(TOOL,(small+cases)*(count-1)+small+changed,rows)
    for event in logs:
        if "selected" in event:
            check_placement(event)
        if "trace" in event:
            validate(plan,event["trace"])
        else:
            print(event,file=sys.stderr)
    return dict(program=ENTRY,processors=4,tieredCompilation=False,plan=plan,runs=runs,automatic=logs)


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="give-graph-") as tmp:
        if sys.argv[1:]==["--bench"]:
            print(json.dumps(measurement(Path(tmp)),indent=2))
        elif sys.argv[1:] in ([],["--cpu-only"]):
            controls(Path(tmp),len(sys.argv)>1)
            print("Graph dependencies, values and fallback passed.")
        else:
            sys.exit("usage: graphs.py [--cpu-only|--bench]")
