"""Read-only arm64 entry-point diagnostics for the exact published comparison binaries."""
from collections import Counter
from pathlib import Path
import re
import subprocess

import campaign as c


def output(*args):
    return subprocess.check_output(args,cwd=c.ROOT,env=c.ENV,text=True)


def inspect(binary,symbols,name,dumper):
    lines = output("nm","-n",symbols).splitlines()
    entries = [(int(fields[0],16),fields[2]) for line in lines if len(fields:=line.split())==3]
    index = next(i for i,(_,n) in enumerate(entries) if n==name)
    start = entries[index][0]
    stop = next(addr for addr,_ in entries[index+1:] if addr>start)
    dis = output(dumper,"-d","-z",f"--start-address={start}",f"--stop-address={stop}",binary)
    parsed = re.findall(r"^([a-f0-9]+):\s+[a-f0-9]{8}\s+(\S+)",dis,re.M)
    c.need([int(x,16) for x,_ in parsed]==list(range(start,stop,4)), "unexpected disassembly range")
    counts = Counter(op for _,op in parsed if op not in ("nop","udf","brk"))
    return dict(binary_sha256=c.sha(binary),symbol_file_sha256=c.sha(symbols),
                symbol=name,span_bytes=stop-start,instructions=sum(counts.values()),opcodes=dict(counts),
                divides=counts["sdiv"]+counts["udiv"],
                branches=sum(n for op,n in counts.items() if op.startswith("b.") or
                             op in ("b","cbz","cbnz","tbz","tbnz")),
                calls=counts["bl"]+counts["blr"]),dis


def main():
    dumper = output("xcrun","-f","llvm-objdump").strip()
    target = c.OUT/"code"
    target.mkdir(exist_ok=True)
    pins = c.read(c.OUT/"pins.json")
    data = {}
    for family in c.FAMILIES:
        folder = c.OUT/family
        plan = c.read(folder/"plan.json")["body"]["exports"][0]["plan"]
        ops = Counter(s["activity"]["name"] for s in plan["steps"])
        data[family] = dict(slots=len(plan["steps"]),operations=dict(ops))
        for arm in ("aot","cs-aot","native"):
            if arm=="native":
                binary = symbols = folder/"native"
                name = "_run"
            else:
                binary = folder/arm/"Measure"
                symbols = folder/arm/"Measure.dSYM/Contents/Resources/DWARF/Measure"
                name = "_GiveNumeric_Give_Generated_Numeric__Run"
            result, dis = inspect(binary,symbols,name,dumper)
            c.need(result["binary_sha256"]==pins["files"][str(binary.relative_to(c.ROOT))],"binary drift")
            (target/(family+"-"+arm+".txt")).write_text(dis.replace(str(c.ROOT)+"/",""))
            data[family][arm]=result
            print(family, arm, result["instructions"],result["branches"],result["divides"])
    c.save(target/"summary.json",dict(architecture="arm64",families=data,
        interpretation="Static linked symbol spans up to the next symbol. Excludes padding nops, udf and brk. Branch counts exclude calls and returns. Neither executed instructions nor a time attribution."))


if __name__=="__main__":
    main()
