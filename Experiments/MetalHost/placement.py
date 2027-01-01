# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run with --cpu-only on a host without Metal. No device override in the product."""
import base64
import json
import os
from pathlib import Path
import random
import shutil
import statistics
import subprocess
import sys
import tempfile
import time

HERE = Path(__file__).resolve().parent
PROGRAMS = HERE.parent / "ArrayFusionChecks"
TOOL = HERE / "bin/Release/net10.0/MetalHost.dll"
SMOOTH = PROGRAMS / "Smooth.gv"


def check(test, reason):
    if not test:
        raise RuntimeError(reason)


def line(data):
    return b"0," + base64.b64encode(data) + b"\n"


def average(data):
    out = bytearray(len(data))
    total = sum(data[:127])
    for i in range(len(data)-127):
        total += data[i+127]
        out[i] = (total+64)//128
        total -= data[i]
    return bytes(out)


def run(tool, program, files, expected, mode="auto", error=None, fault="", cache="off", processors=4):
    # Validate every record, including those before a deliberate interruption.
    # A bad device response cannot erase a prior record or publish a new one.
    args = ["dotnet", tool, mode, "--bytes", program, *files]
    with tempfile.TemporaryFile() as sink:
        p = subprocess.run(args, stdin=subprocess.DEVNULL, stdout=sink, stderr=subprocess.PIPE,
                           env=dict(os.environ, DOTNET_PROCESSOR_COUNT=str(processors), DOTNET_TieredCompilation="0",
                                    TEST_FAULT=fault, GIVE_PLACEMENT_CACHE=str(cache)),
                           timeout=90)
        log = p.stderr.decode()
        check((p.returncode == 0 if error is None else p.returncode == 1 and error in log), log)
        sink.seek(0)
        count = 0
        for name in files:
            row = sink.readline()
            if not row:
                break
            check(row == expected[name], f"wrong output at {count+1} for {program.name}: {log}")
            count += 1
        check(not sink.read(1), "duplicate output")
        if error is None:
            check(count == len(files), f"missing output {count}: {log}")
        else:
            check(count < len(files), "published failed result")
        return log, count


def portable(folder):
    copy = folder/"CPU only"
    shutil.copytree(TOOL.parent, copy, ignore=shutil.ignore_patterns("*.dylib"))
    tool = copy/TOOL.name
    a, b, c = [folder/name for name in ("a", "b", "c")]
    a.write_bytes(bytes([11, 12, 13]))
    b.write_bytes(bytes([255, 11, 12]))
    c.write_bytes(b"")
    result = {a:b"0,132\n", b:b"0,858\n", c:b"0,7\n"}
    log, _ = run(tool, PROGRAMS/"Direct.gv", [a,b,c]*20, result)
    check("Metal unavailable" in log and "metal=0 checkedTrials=0" in log, log)
    run(tool, SMOOTH, [a], {}, "gpu", "libGiveMetal" if sys.platform == "darwin" else "requires macOS")
    # Same workload as the GPU trial. No native library in the tool folder.
    data = random.Random(818).randbytes(1 << 20)
    a.write_bytes(data)
    result = {a:line(average(average(data)))}
    log, _ = run(tool, SMOOTH, [a]*26, result)
    check("cpu=26 metal=0 checkedTrials=0" in log, log)
    # An ordinary Give failure remains a single result. The next file runs.
    b.write_bytes(bytes(262134))
    run(tool, PROGRAMS/"Signal.gv", [c,b,c], {c:b"0,7\n", b:b"5,0\n"})
    print("PASS relocated CPU-only tool, mixed contents, repeated large stencil, failure and recovery", flush=True)
    return copy


def live(folder, copy):
    inputs, expected = [], {}
    for n in [16384, 1048576]:
        for seed in [379, 823]:
            path = folder/f"{n}-{seed}"
            data = random.Random(seed).randbytes(n)
            path.write_bytes(data)
            expected[path] = line(average(average(data)))
            inputs.append(path)
    cold, _ = run(TOOL, SMOOTH, [inputs[-1]], expected)
    check("Single request" in cold and "Metal device=" not in cold, cold)
    for path in inputs:
        run(TOOL, SMOOTH, [path], expected, "compare")
    # Last 4 calls include a switch back to the small size. Timings and
    # winners depend on the machine. Correctness is independent of both.
    cache = folder/"real history"
    log, _ = run(TOOL, SMOOTH, inputs * 36 + inputs[::-1], expected, cache=cache)
    print("PASS live mixed inputs", log, sep="\n", flush=True)
    check("Placement cpu=" in log and "history=miss" in log, log)
    # The winner is machine-dependent. A completed comparison must survive
    # the process, and data must still come from each new file.
    fresh = folder/"fresh"
    data = random.Random(1207).randbytes(1 << 20)
    fresh.write_bytes(data)
    expected[fresh] = line(average(average(data)))
    again, _ = run(TOOL, SMOOTH, [fresh,inputs[-1]] * 12, expected, cache=cache)
    if any("bytes=1048576" in row and "metalUs=" in row for row in log.splitlines()):
        check("history=hit" in again, again)
    print("PASS live new process", again, sep="\n", flush=True)
    # Verify every byte at a previously unseen length, including the tail.
    nearby_file = folder/"unaligned"
    data = random.Random(1298).randbytes(786433)
    nearby_file.write_bytes(data)
    expected[nearby_file] = line(average(average(data)))
    shifted, _ = run(TOOL, SMOOTH, [nearby_file]*24, expected, cache=cache)
    check("history=hit" not in shifted, shifted)
    print("PASS live new length", shifted, sep="\n", flush=True)
    log, _ = run(copy/TOOL.name, SMOOTH, [inputs[-1]]*10, expected, cache=cache)
    check("Metal unavailable" in log and "history=hit" not in log and "cpu=10 metal=0" in log, log)


def simulated(folder, copy):
    # Stubs in an isolated replica exercise faults that are hard to provoke
    # with a real device. An all-zero signal has an all-zero result.
    source = folder/"driver.c"
    source.write_text(r"""
#include <stdio.h>
#include <string.h>
#include <stdlib.h>
#include <unistd.h>
static int calls;
void *give_neighborhood_open(const char *source, unsigned n, int first, int stages) {
    fprintf(stderr, "opened-stub\n");
    return getenv("TEST_FAULT")[0]=='n' ? NULL : &calls;
}
void give_loop_close(void *handle) { fprintf(stderr, "closed-stub\n"); }
int give_loop_run(void *s, unsigned char *in, unsigned char *out, unsigned n, int *result, double *seconds) {
    ++calls;
    *seconds = 0;
    result[0] = result[1] = 0;
    memset(out, 0, n);
    switch (getenv("TEST_FAULT")[0]) {
        case 'd': usleep(120000); break;
        case 's': if (calls > 104 && calls <= 111) usleep(60000); break;
        case 'b': result[0] = 3; break;
        case 'w': out[0] = 1; break;
        case 'f': out[0] = 1; return 1;
        case 'l': if (calls == 9) { out[0] = 1; return 1; } break;
    }
    return 0;
}
""")
    subprocess.run(["xcrun","clang","-dynamiclib",source,"-o",copy/"libGiveMetal.dylib"],check=True,timeout=30)
    raw = folder/"zeros"
    raw.write_bytes(bytes(1 << 20))
    expected = {raw:line(raw.read_bytes())}
    for fault, error in [("none-available",None), ("failed-dispatch",None), ("lost-after-selection",None),
                         ("bad-status","Invalid transform status"), ("wrong-value","disagree")]:
        log, count = run(copy/TOOL.name, SMOOTH, [raw]*48, expected, error=error, fault=fault)
        check(log.count("opened-stub") == 1, log)
        check(log.count("closed-stub") == int(fault != "none-available"),log)
        if error:
            check(count in (7,24) and "disabled" not in log, log)
        else:
            check(log.count("disabled for this run") == 1, log)
        if fault == "lost-after-selection":
            check("choice=metal" in log and "cpu=48 metal=0 checkedTrials=8" in log, log)
    # After the warm call, seven trials and 96 served requests, the next
    # window encounters a slower device. Its latency recovers while the
    # CPU serves the next 96 inputs. The same process should switch back.
    log, _ = run(copy/TOOL.name, SMOOTH, [raw]*240, expected, fault="slower")
    decisions = [row.split("choice=")[1].split()[0] for row in log.splitlines() if "choice=" in row]
    check(decisions == ["metal", "cpu", "metal"] and "cpu=125 metal=115 checkedTrials=22" in log,log)
    print("PASS simulated temporary slowdown", log, sep="\n", flush=True)
    print("PASS no device, dispatch loss during and after trials, mismatch, invalid status, slowdown and disposal")
    history(folder, copy/TOOL.name, raw, expected)


def history(folder, tool, raw, expected):
    cache = folder/"private history"
    def trial(n, fault="", **options):
        return run(tool, SMOOTH, [raw]*n, expected, fault=fault, cache=cache, **options)

    cold, _ = trial(48)
    check("history=miss" in cold and "checkedTrials=8" in cold and "choice=metal" in cold, cold)
    [record] = (cache/"placement-v2").iterdir()
    check(record.stat().st_mode & 0o077 == 0, "cache permissions")
    warm, _ = trial(24)
    check("history=hit" in warm and "cpu=4 metal=20 checkedTrials=4" in warm, warm)
    good = record.read_bytes()
    fields = json.loads(good)
    [sample] = fields["Samples"]
    check(set(fields) == {"Key","Model","Samples"} and set(sample) == {"Bytes","Saved","Measurement"} and
          sample["Bytes"] == 1 << 20 and
          set(sample["Measurement"]) == {"Cpu","Metal","Startup","Wins","Trials"}, fields)
    once, _ = trial(1)
    check("Single request" in once and "history=" not in once and "opened-stub" not in once, once)
    disabled, _ = run(tool, SMOOTH, [raw]*12, expected)
    check("history=" not in disabled and "opened-stub" not in disabled, disabled)
    short, _ = trial(2)
    check("opened-stub" not in short and "cpu=2 metal=0" in short, short)
    other, _ = trial(10, processors=2)
    check("history=hit" not in other and "opened-stub" not in other, other)
    changed = folder/"alternate.gv"
    changed.write_text(SMOOTH.read_text().replace("total + 64", "total + 63"))
    small = folder/"shorter"
    small.write_bytes(bytes((1 << 19) - 1))
    for program, path in [(SMOOTH, small), (changed, raw)]:
        log, _ = run(tool, program, [path]*10, {path:line(path.read_bytes())}, cache=cache)
        check("history=hit" not in log and "opened-stub" not in log, log)
    # The same stub previously supplied a fast result.
    # Driver loss cannot promote an unchecked result or refresh a timestamp.
    for fault in ["none-available", "failed-dispatch"]:
        log, _ = trial(16, fault)
        check("history=hit" in log and "disabled for this run" in log and "cpu=16 metal=0" in log, log)
    log, n = trial(16, "wrong-value", error="disagree")
    check(n == 0 and "history=hit" in log, log)
    check(record.read_bytes() == good, "refusal or outage trained history")

    def update(**values):
        return json.dumps(fields | {"Samples":[sample | values]}).encode()

    for bad in [b"{", b" "*4097, json.dumps(fields | {"Samples":[sample]*17}).encode(),
                json.dumps(fields | {"Key":"0"*64}).encode(),
                json.dumps(fields | {"Model":"0"*64}).encode(), update(Saved=0), update(Bytes=524288),
                update(Saved=sample["Saved"]+86400), update(Measurement=None),
                update(Measurement=sample["Measurement"] | {"Metal":-1})]:
        record.write_bytes(bad)
        log, _ = trial(8)
        check("history=hit" not in log and "opened-stub" not in log and record.read_bytes() == bad, log)
    # A win on a long stream still has to cover a fresh process's startup.
    record.write_bytes(update(Measurement=sample["Measurement"] | {"Startup":30000000000}))
    log, _ = trial(10)
    check("history=hit" in log and "opened-stub" not in log, log)
    record.write_bytes(good)
    slow, _ = trial(20, "delayed")
    check("history=hit" in slow and "choice=cpu" in slow and "cpu=20 metal=0 checkedTrials=4" in slow, slow)
    cpu = record.read_bytes()
    check(good != cpu, "new CPU measurement missing")
    avoid, _ = trial(48)
    check("history=hit" in avoid and "opened-stub" not in avoid and record.read_bytes() == cpu, avoid)
    nearby(folder, tool, cache, record, good, cpu, raw, expected)
    # A file in place of the directory must not block learning in memory.
    blocked = folder/"blocked"
    blocked.write_bytes(b"leave alone")
    log, _ = run(tool, SMOOTH, [raw]*48, expected, cache=blocked)
    check("choice=metal" in log and blocked.read_bytes() == b"leave alone", log)
    print("PASS cross-process CPU and GPU history, startup, changed target, model, shape, expiry, corrupt and unwritable cache")


def nearby(folder, tool, cache, record, good, cpu, raw, expected):
    half, mid = folder/"half", folder/"mid"
    for path, length in ((half, 524288), (mid, 786432)):
        data = bytes(length)
        path.write_bytes(data)
        expected[path] = line(data)

    def probe(path, count=16, **kwargs):
        return run(tool, SMOOTH, [path]*count, expected, cache=cache, **kwargs)

    # A genuinely slower bridge measured at 1 MiB. No made-up timings for
    # the smaller size may be written just because its prediction says CPU.
    log, _ = probe(mid)
    check("history=nearby fromBytes=1048576" in log and "reason=prior-cpu" in log, log)
    check(record.read_bytes() == cpu and len(list(record.parent.iterdir())) == 1, log)
    record.write_bytes(good)
    log, count = probe(mid, fault="wrong-value", error="disagree")
    check("history=nearby" in log and count == 0 and record.read_bytes() == good, log)
    log, _ = probe(half, 24)
    check("history=nearby fromBytes=1048576" in log and "cpu=4 metal=20 checkedTrials=4" in log, log)
    [other] = [p for p in record.parent.iterdir() if p != record]
    lower = other.read_bytes()
    record.write_bytes(cpu)
    # Opposite predictions force cold behavior. With only 16 files there
    # is too little work to start the regular trial.
    log, _ = probe(mid)
    check("history=nearby" not in log and "opened-stub" not in log and other.read_bytes()==lower, log)
    record.write_bytes(good)
    log, _ = probe(mid)
    check("history=nearby fromBytes=524288,1048576" in log and "checkedTrials=4" in log, log)
    check([s["Bytes"] for s in json.loads(other.read_bytes())["Samples"]] == [786432,524288], log)
    record.write_bytes(cpu)
    log, _ = probe(mid)
    check("history=hit" in log and "checkedTrials=4" in log, log)
    # A missing upper observation forces an upward prediction from below.
    record.unlink()
    log, _ = probe(raw)
    check("history=nearby fromBytes=786432" in log and "checkedTrials=4" in log, log)
    # Equal model and length, strong performance at 1 MiB, but too little
    # work at half the size to cover the assumed startup and three checks.
    other.unlink()
    fields = json.loads(good)
    cost = fields["Samples"][0]["Measurement"]
    cost.update(Cpu=20000000, Metal=1000000, Startup=70000000)
    record.write_text(json.dumps(fields))
    log, _ = probe(half, 8)
    check("reason=prior-setup-cost" in log and "opened-stub" not in log, log)
    # A marginal lead which could reverse at half the size is inconclusive.
    cost.update(Metal=15000000, Startup=1000000)
    record.write_text(json.dumps(fields))
    log, _ = probe(half)
    check("history=nearby" not in log and "opened-stub" not in log, log)
    # A measurement completing in this run can inform a waiting shape,
    # including when persistent history is disabled.
    log, _ = run(tool, SMOOTH, [mid] + [raw]*48 + [mid]*23, expected)
    check("history=nearby fromBytes=1048576 inProcess=true" in log and "checkedTrials=12" in log, log)
    print("PASS cross-size advice in both directions, same run, disagreement, no extrapolation and exact override")


def seed_sizes(folder):
    # Build two histories from scratch. Every timed target gets a separate
    # copy containing only the other size, never an earlier target result.
    for size in (524288, 1048576):
        path = folder/f"seed-{size}"
        data = random.Random(731).randbytes(size)
        path.write_bytes(data)
        log, _ = run(TOOL, SMOOTH, [path]*72, {path:line(average(average(data)))},
                     cache=folder/f"history-{size}")
        check("checkedTrials=8" in log, log)
        print(f"Seed {size}", log, file=sys.stderr)


def measure(folder, experiment):
    history = experiment == "--measure-history"
    sizes = experiment == "--measure-sizes"
    # Time the whole CLI process. The correctness suite separately reads
    # every output byte. The timing sink accepts writes without disk I/O.
    if history or sizes:
        tools = [("off",TOOL), ("empty",TOOL), ("other" if sizes else "prior",TOOL)]
    else:
        replica = folder/"baseline"
        shutil.copytree(TOOL.parent, replica, ignore=shutil.ignore_patterns("*.dylib"))
        tools = [("cpuOnly",replica/TOOL.name), ("auto",TOOL)]
    cases = [(SMOOTH,16384), (SMOOTH,1048576), (PROGRAMS/"Edges.gv",1048576)]
    if sizes:
        seed_sizes(folder)
        cases = [(SMOOTH, n) for n in (16384, 524288, 786432, 1048576)]
    samples = []
    for k in range(3):
        for program, size in cases[k:]+cases[:k]:
            paths = [folder/"a",folder/"b"]
            for seed, path in enumerate(paths):
                path.write_bytes(random.Random(seed+123).randbytes(size))
            for mode, tool in (tools if k%2 == 0 else tools[::-1]):
                args = ["dotnet",tool,"auto","--bytes",program,*(paths*36)]
                cache = "off"
                if mode in ("empty","prior"):
                    # When order reverses, read the preceding round's history.
                    seed_round = k-1 if mode == "prior" and k%2 else k
                    cache = str(folder/f"{program.stem}-{size}-{seed_round}")
                if mode == "other":
                    seed_size = 524288 if size == 1048576 else 1048576
                    cache = str(folder/f"other-{size}-{k}")
                    shutil.copytree(folder/f"history-{seed_size}",cache)
                env = dict(os.environ,DOTNET_PROCESSOR_COUNT="4",DOTNET_TieredCompilation="0",
                           GIVE_PLACEMENT_CACHE=cache)
                start = time.perf_counter_ns()
                p = subprocess.run(args, env=env, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                                   stderr=subprocess.PIPE, timeout=90,check=True)
                elapsed = (time.perf_counter_ns()-start)/1e6
                log = p.stderr.decode()
                check("Placement cpu=" in log,log)
                if sizes:
                    check("history=hit" not in log, log)
                samples.append(dict(program=program.name, bytes=size, calls=72, trial=k+1, path=mode,
                                    milliseconds=elapsed, decisions=log.splitlines()))
                if mode == "other":
                    samples[-1]["seedBytes"] = seed_size
    for program, size in cases:
        for mode, _ in tools:
            times = [r["milliseconds"] for r in samples if (r["program"],r["bytes"],r["path"]) ==
                     (program.name,size,mode)]
            print(program.name,size,mode,round(statistics.median(times),2),"ms",file=sys.stderr)
    print(json.dumps(samples,indent=2))


if __name__ == "__main__":
    measures = ("--measure", "--measure-history", "--measure-sizes")
    if len(sys.argv) > 2 or (len(sys.argv)==2 and sys.argv[1] not in ("--cpu-only", *measures)):
        sys.exit("usage: placement.py [--cpu-only | --measure | --measure-history | --measure-sizes]")
    with tempfile.TemporaryDirectory(prefix="give-placement-") as scratch:
        folder = Path(scratch)
        if sys.argv[1:] and sys.argv[1] in measures:
            measure(folder, sys.argv[1])
        else:
            copy = portable(folder)
            if not sys.argv[1:]:
                live(folder, copy)
                simulated(folder, copy)
