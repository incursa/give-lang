# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare eager staging and demand-driven graph transfers in paired rounds."""
import base64
import json
from pathlib import Path
import ctypes as c
import subprocess
import runpy
import statistics
import sys
import tempfile

graph = runpy.run_path(str(Path(__file__).with_name("graphs.py")))
check, invoke, inputs, transfers = (graph[k] for k in ("check","invoke","inputs","transfers"))
median = statistics.median


def check_plan(entry, paths):
    plan = json.loads(invoke("explain",entry=entry)[0])
    raw,log = invoke("bench",paths,entry)
    run = json.loads(raw)
    run["device"] = log.splitlines()[0]
    run["entry"] = entry
    check(len(run["samples"])==63,"incomplete trial")
    for sample in run["samples"]:
        transfers(plan,run["sizes"],sample)
        if sample["mode"]=="Cpu":
            check(sample["staged"] is None, "unexpected CPU baseline")
            continue
        transfers(plan,run["sizes"],sample["staged"],True)
        transfers(plan,run["sizes"],sample["second"]["resident"])
        transfers(plan,run["sizes"],sample["second"]["staged"],True)
        if sample["mode"]=="Metal":
            check(sample["traffic"]["DirectEdges"]=={
                "Monitor.Inspect":4, "Monitor.Bands":2, "Monitor.Trend":0
            }[entry],"wrong number of direct edges")
    return run


def devices(row):
    return tuple(v["Slot"] for v in row["trace"] if v["Device"]=="Metal")


def describe(rows):
    # Each block has both call orders. Estimate the change from paired
    # times, preserving the correlation under frequency and queue changes.
    def times(row):
        return ((row["staged"]["us"] + row["second"]["staged"]["us"])/2,
                (row["us"] + row["second"]["resident"]["us"])/2)
    def traffic(x):
        return x["traffic"]["Uploaded"]+x["traffic"]["Downloaded"]
    def same(row):
        return (devices(row)==devices(row["staged"])==
                devices(row["second"]["resident"])==devices(row["second"]["staged"]))
    matched = [x for trial in rows for x in trial if same(x)]
    def summary(selected):
        pairs = [times(row) for row in selected]
        if not pairs:
            return None
        return dict(blocks=len(pairs),stagedUs=median(b for b,a in pairs),residentUs=median(a for b,a in pairs),
                    medianPercentLess=round(100*median((b-a)/b for b,a in pairs),2),
                    wins=sum(a<b for b,a in pairs),
                    medianSavedBytes=median(traffic(x["staged"])-traffic(x) for x in selected))
    return dict(allBlocks=summary([x for trial in rows for x in trial]),matched=summary(matched),
                processChanges=[summary(t)["medianPercentLess"] for t in rows])

def native_lifetime():
    # Drive the real shared buffers directly to exercise checks that a valid
    # schedule should never trip. Use the first emitted smoothing pass.
    tool = graph["TOOL"]
    source = subprocess.check_output(["dotnet",tool,"msl","--bytes",
                                      graph["PROGRAM"].with_name("Pulse.gv")],timeout=30)
    lib = c.CDLL(str(tool.parent/"libGiveMetal.dylib"))
    handle, number, byte_ptr = c.c_void_p, c.c_uint32, c.POINTER(c.c_ubyte)
    create = lib.give_neighborhood_open
    create.argtypes = [c.c_char_p,number,c.c_int,c.c_int]
    create.restype = handle
    run = lib.give_graph_run
    run.argtypes = [handle,handle,byte_ptr,number,c.c_uint64,c.POINTER(number),
                    c.POINTER(c.c_double),c.POINTER(c.c_double)]
    read = lib.give_graph_read
    read.argtypes = [handle,c.c_uint64,byte_ptr,number,c.c_int]
    close = lib.give_loop_close
    close.argtypes, close.restype = [handle],None
    n = 127
    start,end,control = c.c_double(),c.c_double(),(number*2)()
    buf = (c.c_ubyte*n)(*range(n))
    result = (c.c_ubyte*n)()
    a,b = create(source,n,0,1),create(source,n,0,1)
    try:
        check(a and b,"could not open test sessions")
        def submit(dest,src,ticket,length=n):
            return run(dest,src,None if src else buf,length,ticket,control,c.byref(start),c.byref(end))
        check(submit(b,a,1)<0 and read(a,1,result,n,0)<0,"uninitialized producer")
        check(submit(a,None,1)==0 and submit(a,None,1)<0,"duplicate job")
        check(submit(b,a,2)<0 and submit(b,a,1,n-1)<0,"wrong ticket or extent")
        check(submit(b,a,1)==0 and read(b,1,result,n,0)==0,"missing resident edge")
        check(bytes(result)[1:-2]==bytes(buf)[1:-2],"unexpected second pass")
        check(read(a,1,result,n,0)==0 and bytes(result)[1:-1]==bytes(buf)[1:-1],"lost shared source")
        check(read(a,1,result,n,1)==0 and read(a,2,result,n,1)<0,"comparison lifetime")
        buf[64] = 0
        check(submit(a,None,2)==0 and read(a,1,result,n,0)<0,"stale read")
        check(submit(b,a,2)==0 and read(b,2,result,n,0)==0 and result[64]==40,"stale value")
    finally:
        close(a)
        close(b)


def verify(folder):
    native_lifetime()
    # Both GPU consumers share a GPU-only intermediate. Check every output
    # independently, including zero lengths and incomplete smoothing windows.
    for n in (0,127,128,997,1048576):
        paths = inputs(folder,[n])
        baseline = graph["average"](paths[0].read_bytes())
        change = bytearray(n)
        for i in range(2,n-3):
            change[i] = abs(baseline[i+3]-baseline[i-2])
        expected = graph["line"](graph["average"](baseline), change)
        for mode in ("gpu","compare"):
            check(invoke(mode,paths,"Monitor.Bands")[0]==expected,f"{mode} size {n}")
    # One result is published twice, consumed by a CPU join and also used
    # directly by another transform. There must be only one host copy of it.
    source = folder/"Alias.gv"
    source.write_text(graph["PROGRAM"].read_text()+"""
public Inspection Alias(bytes x) {
    var y = Smooth(x);
    var z = Changes(y);
    return Inspection(y, y, ConcatBytes(y, z));
}
""")
    paths = inputs(folder,[16384])
    out,_ = invoke("compare",paths,"Monitor.Alias",source)
    _,a,b,c = out.strip().split(b",")
    check(a==b and base64.b64decode(c).startswith(base64.b64decode(a)),"alias publication")
    run = json.loads(invoke("bench",paths,"Monitor.Alias",source)[0])
    plan = json.loads(invoke("explain",entry="Monitor.Alias",source=source)[0])
    for row in run["samples"]:
        transfers(plan,run["sizes"],row)
        if row["mode"]=="Metal":
            check(row["traffic"]["Readbacks"]==2 and row["traffic"]["DirectEdges"]==1,
                  "shared host copy missing")


def bench(folder):
    cases = [("Monitor.Inspect", (524288,524288,131072)), ("Monitor.Bands",(1048576,)),
             ("Monitor.Trend",(1048576,524288))]
    runs = []
    for i in range(5):
        turn = i%len(cases)
        for entry,sizes in cases[turn:]+cases[:turn]:
            runs.append(dict(process=i+1,**check_plan(entry,inputs(folder,sizes))))
    summary = {}
    for entry,_ in cases:
        summary[entry] = {}
        for mode in ("Metal","Adaptive"):
            groups = [[x for x in run["samples"] if x["mode"]==mode] for run in runs if run["entry"]==entry]
            result = describe(groups)
            summary[entry][mode] = result
            print(entry,mode,result,file=sys.stderr)
    print(json.dumps(dict(processors=4,tieredCompilation=False,summary=summary,runs=runs),indent=2))


if __name__=="__main__":
    with tempfile.TemporaryDirectory(prefix="give-resident-") as tmp:
        if sys.argv[1:]==["--bench"]:
            bench(Path(tmp))
        elif len(sys.argv)==1:
            verify(Path(tmp))
            print("Shared publication, hidden buffer and transfer checks passed.")
        else:
            sys.exit("usage: residency.py [--bench]")
