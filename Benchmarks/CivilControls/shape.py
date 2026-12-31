"""Inspect the linked ARM64 calendar functions without launching a measured process."""
from collections import Counter
import re
import subprocess
from retest import c, inputs, PREFIX, need


def inspect(exe, managed):
    address_file = exe.parent/"Measure.dSYM/Contents/Resources/DWARF/Measure" if managed else exe
    if managed:
        def uuid(path):
            return subprocess.check_output(["xcrun","dwarfdump","--uuid",path],text=True).split()[1]
        need(uuid(exe) == uuid(address_file), "symbol mismatch")
    symbols = subprocess.check_output(["nm","-n",address_file],text=True)
    label = "_GiveNumeric_Give_Generated_Numeric__Run" if managed else "_run"
    following = "_Measure_Program___Main__" if managed else "_main"
    def address(name):
        return int(re.search(r"^([0-9a-f]+) \w "+name+r"$",symbols,re.M)[1],16)
    start,end = address(label),address(following)
    text = subprocess.check_output(["xcrun","llvm-objdump","-dz","--start-address="+hex(start),
                                    "--stop-address="+hex(end),exe],text=True)
    codes = re.findall(r"^([a-f0-9]+):\s+[a-f0-9]{8}\s+([a-z0-9.]+)", text, re.M)
    need([int(pc,16) for pc,_ in codes] == list(range(start,end,4)), "unexpected disassembly")
    ops = Counter(mnemonic for _,mnemonic in codes)
    cond = sum(n for op,n in ops.items() if op.startswith("b.") or op in ("cbnz","cbz","tbz","tbnz"))
    return dict(span=end-start,instructions=len(codes)-ops["udf"]-ops["nop"],padding=ops["udf"]+ops["nop"],conditional=cond,
                moves=ops["mov"]+ops["movk"]+ops["movz"],pairs=ops["ldp"]+ops["stp"],mulhigh=ops["smulh"]+ops["umulh"],divide=ops["sdiv"]+ops["udiv"])


if __name__ == "__main__":
    files = inputs()
    for path in (PREFIX,"tmp/matched/civil/cs-aot/Measure","tmp/matched/civil/native"):
        executable = c.ROOT/path
        need(c.sha(executable) == files[path], "stale binary")
        print(path,inspect(executable,executable.name == "Measure"))
