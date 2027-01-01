# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Verify grouped Metal commands and time them against per-slot dispatch."""
import ctypes as c
import json
from pathlib import Path
import runpy
import statistics
import subprocess
import sys
import tempfile

graph = runpy.run_path(str(Path(__file__).with_name("graphs.py")))
check, invoke, inputs, transfers = (graph[k] for k in ("check", "invoke", "inputs", "transfers"))
median = statistics.median


def native():
    tool = graph["TOOL"]
    msl = subprocess.check_output(["dotnet", tool, "msl", "--bytes",
                                   graph["PROGRAM"].with_name("Pulse.gv")], timeout=30)
    marker = b"kernel void give_step0(PARAMETERS) {"
    corrupted = msl.replace(marker, marker+b" if (lane==0 && group==0) control[1]=7;")
    check(corrupted != msl, "test did not inject a failure")
    lib = c.CDLL(str(tool.parent/"libGiveMetal.dylib"))
    handle, number, data = c.c_void_p, c.c_uint32, c.POINTER(c.c_ubyte)

    class Step(c.Structure):
        _fields_ = [("dest", handle), ("parent", handle), ("input", data), ("count", number)]

    create = lib.give_neighborhood_open
    create.argtypes, create.restype = [c.c_char_p, number, c.c_int, c.c_int], handle
    batch = lib.give_graph_batch
    batch.argtypes = [c.POINTER(Step), c.c_int, c.c_uint64, c.POINTER(c.c_double), c.POINTER(c.c_double)]
    read = lib.give_graph_read
    read.argtypes = [handle, c.c_uint64, data, number, c.c_int]
    close = lib.give_loop_close
    close.argtypes, close.restype = [handle], None
    n = 127
    buf = (c.c_ubyte*n)(*range(n))
    out = (c.c_ubyte*n)()
    a,b,d,e,bad = [create(program,n,0,1) for program in [msl]*4+[corrupted]]
    try:
        check(all([a,b,d,e,bad]), "pipeline creation")
        def run(ticket, *steps):
            start,end = c.c_double(), c.c_double()
            return batch((Step*len(steps))(*steps),len(steps),ticket,c.byref(start),c.byref(end))

        first = Step(a,None,buf,n)
        second = Step(b,a,None,n)
        third = Step(d,b,None,n)
        fourth = Step(e,d,None,n)
        for steps in [(first,)*9, (first,first), (second,first), (second,third),
                      (first,Step(b,a,buf,n)), (first,Step(b,a,None,n-1)), (first,Step(b,b,None,n))]:
            check(run(1,*steps)<0,"invalid batch admitted")
        check(run(1,first,second)==0 and run(1,first,second)<0, "duplicate command")
        check(run(2,third,fourth)<0 and run(1,third,fourth)==0, "external parent ticket")
        check(read(e,1,out,n,0)==0 and bytes(out)[5:-5]==bytes(buf)[5:-5],"ordered result")
        check(run(2,first,Step(bad,a,None,n),Step(d,bad,None,n))==-2,"missing hidden failure")
        for session in (a,bad,d):
            check(read(session,2,out,n,0)<0,"partial result escaped a failed command")
        check(run(3,first,second,third,fourth)==0 and read(e,3,out,n,0)==0,"recovery")
    finally:
        for session in (a,b,d,e,bad):
            close(session)


def commands(row):
    return max((v["Submission"] for v in row["trace"]),default=0)


def verify(folder):
    native()
    # Each result is exported, preventing fusion. Cross the group cap
    # with a dependency from the last slot in group one into group two.
    source = folder/"Ten.gv"
    names = [f"a{i}" for i in range(1,11)]
    source.write_text(graph["PROGRAM"].read_text()+"\npublic record Sequence { "+
        " ".join("bytes "+x+";" for x in names)+" }\npublic Sequence Ten(bytes a0) {\n"+
        "\n".join(f"    var a{i+1} = Smooth(a{i});" for i in range(10))+
        "\n    return Sequence("+", ".join(names)+");\n}\n")
    entry = "Monitor.Ten"
    plan = json.loads(invoke("explain",entry=entry,source=source)[0])
    paths = inputs(folder,[129])
    data = paths[0].read_bytes()
    expected = []
    for i in range(10):
        data = bytes([0]+[(a+2*b+d)//4 for a,b,d in zip(data,data[1:],data[2:])]+[0])
        expected.append(data)
    check(invoke("gpu",paths,entry,source)[0]==graph["line"](*expected),"cross-command values")
    run = json.loads(invoke("bench",paths,entry,source)[0])
    graph["check_placement"](run["placement"])
    for sample in run["samples"]:
        if sample["mode"]=="Metal":
            first = sample["commands"]["groupedFirst"]
            for i,row in enumerate(sample["commands"]["trials"]):
                transfers(plan,run["sizes"],row)
                check(commands(row)==(2 if first==(i in (0,3)) else 10),"batch bound")


def summarize(rows):
    pairs = [((a["us"]+b["us"])/2,(x["us"]+y["us"])/2) for a,b,x,y in rows]
    if not pairs:
        return None
    return dict(blocks=len(rows),separateUs=median(a for a,b in pairs),groupedUs=median(b for a,b in pairs),
                medianPercentLess=round(100*median((a-b)/a for a,b in pairs),2),
                wins=sum(b<a for a,b in pairs),
                separateCommands=median(commands(r) for block in rows for r in block[:2]),
                groupedCommands=median(commands(r) for block in rows for r in block[2:]),
                groupedOverlapBlocks=sum(any(v["overlapUs"]>0 for v in block[2:]) for block in rows))


def ordered(sample):
    a,b,c,d = sample["commands"]["trials"]
    return (b,c,a,d) if sample["commands"]["groupedFirst"] else (a,d,b,c)


def bench(folder):
    cases = [("Monitor.Inspect",(524288,524288,131072),2), ("Monitor.Bands",(1048576,),1),
             ("Monitor.Trend",(1048576,524288),1), ("Monitor.main",(524288,524288),1)]
    runs = []
    plans = {e:json.loads(invoke("explain",entry=e)[0]) for e,_,_ in cases}
    for i in range(5):
        turn = i%len(cases)
        for entry,sizes,expected in cases[turn:]+cases[:turn]:
            raw,log = invoke("bench",inputs(folder,sizes),entry)
            run = json.loads(raw)
            check(len(run["samples"])==63,"incomplete trials")
            for sample in run["samples"]:
                transfers(plans[entry],run["sizes"],sample)
                if sample["mode"]=="Cpu":
                    check(not commands(sample),"CPU baseline used GPU")
                    continue
                for j,row in enumerate(ordered(sample)):
                    transfers(plans[entry],run["sizes"],row)
                    if j<2:
                        check(commands(row)==sum(v["Device"]=="Metal" for v in row["trace"]),"grouped baseline")
                    elif sample["mode"]=="Metal":
                        check(commands(row)==expected,"unexpected command count")
                    overlap = sum(max(0,min(x["GpuEndUs"],y["EndUs"])-max(x["GpuStartUs"],y["StartUs"]))
                        for x in row["trace"] if x["Submission"] and not x["Position"]
                        for y in row["trace"] if y["Device"]=="CPU")
                    check(abs(row["overlapUs"]-overlap)<1e-6,"double-counted overlap")
            runs.append(dict(process=i+1,entry=entry,device=log.splitlines()[0],**run))
    summary = {}
    for entry,_,_ in cases:
        trials = [r["samples"] for r in runs if r["entry"]==entry]
        summary[entry] = dict(cpuUs=median(x["us"] for t in trials for x in t if x["mode"]=="Cpu"))
        for mode in ("Metal","Adaptive"):
            groups = [[ordered(x) for x in t if x["mode"]==mode] for t in trials]
            rows = [row for group in groups for row in group]
            same = [row for row in rows if len({tuple(v["Device"] for v in x["trace"]) for x in row})==1]
            summary[entry][mode] = dict(allBlocks=summarize(rows),sameDevices=summarize(same),
                processChanges=[summarize(g)["medianPercentLess"] for g in groups])
        print(entry,summary[entry],file=sys.stderr)
    print(json.dumps(dict(processors=4,tieredCompilation=False,plans=plans,summary=summary,runs=runs)))


def cpu_control(folder, processors):
    # Use identical generated code. Only the runtime hardware switch changes.
    entry = "Monitor.main"
    paths = inputs(folder,[524288,524288])
    reference = invoke("cpu",paths,entry)[0]
    trials = []
    for enabled in (1,0,0,1,0,1,1,0):
        env = dict(graph["ENV"],DOTNET_EnableHWIntrinsic=str(enabled),DOTNET_PROCESSOR_COUNT=str(processors))
        def call(mode):
            return subprocess.run(["dotnet",graph["TOOL"],mode,"--graph",entry,graph["PROGRAM"],*paths],
                capture_output=True,env=env,timeout=60,check=True).stdout
        check(call("cpu")==reference,"intrinsic switch changed an output")
        cpu = [row["us"] for row in json.loads(call("bench"))["samples"] if row["mode"]=="Cpu"]
        check(len(cpu)==21,"missing CPU samples")
        trials.append(dict(enabled=enabled,medianUs=median(cpu),cpuUs=cpu))
    print(json.dumps(dict(entry=entry,sizes=[524288,524288],processors=processors,runs=trials)))


if __name__=="__main__":
    with tempfile.TemporaryDirectory(prefix="give-command-") as tmp:
        if sys.argv[1:]==["--bench"]:
            bench(Path(tmp))
        elif sys.argv[1:] in (["--cpu-control"],["--cpu-control","1"]):
            cpu_control(Path(tmp),1 if len(sys.argv)==3 else 4)
        elif len(sys.argv)==1:
            verify(Path(tmp))
            print("Submission ordering, lifetime, hidden errors and group limits passed.")
        else:
            sys.exit("usage: commands.py [--bench|--cpu-control [1]]")
