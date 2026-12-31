"""Generate the boundary cases from two parameters and ordinary library source."""
from hashlib import sha256
import json
from pathlib import Path
import random
import struct

PAIRS = 65536
DATA = "422d06f2c2049d6fd9c388aa8e7f5cd7b4c79368b6b42a92e40cc4e1bcac34d4"


def inputs():
    # The same unsigned 32-bit records as Benchmarks/Native/run.py.
    rng = random.Random(152026)
    data = b"".join(struct.pack("<II", rng.getrandbits(32), rng.getrandbits(32)) for _ in range(PAIRS))
    if sha256(data).hexdigest() != DATA:
        raise ValueError("Different input generator")
    return data


def chain(length, end="return VALUE;", fan=None):
    lines = []
    previous = "x"
    for i in range(length):
        right = fan if fan and i == length - 1 else "k"
        lines.append(f"var p{i} = {previous} {'+' if i % 2 == 0 else '*'} {right};")
        previous = f"p{i}"
    lines.append(end.replace("VALUE", previous))
    return "\n".join(lines)


def cases():
    test = "if (k) { return VALUE; } else { return x; }"
    shared = """var a=x+x; var b=a+a; var c=b+b; var d=c+c;
var e=d+c; var f=e+b; var g=f+a; var h=g+"""
    return {
        "Linear32": chain(30), "Linear33": chain(31),
        "Branch32": chain(29, test), "Branch33": chain(30, test),
        "Fan64": chain(29, test, "p0"), "Fan66": chain(29, test, "p1"),
        "Shared64": shared + "x; " + test.replace("VALUE", "h"),
        "Shared66": shared + "a; " + test.replace("VALUE", "h"),
        "Base31": chain(29), "Dead32": "var u=x/k;\n" + chain(29),
        "UnusedDivision": "var u=x/k;\n" + chain(30),
        "Cross": chain(30, "var v=Pick(k, VALUE, x); return v + VALUE;"),
        "Nested": chain(30, "if (x) { return Adjust(k, VALUE, x); } else { return k; }"),
        "Serial": chain(30)
    }


def generate(path):
    definitions = cases()
    source = """int Pick(int flag, int a, int b) { if (flag) { return a; } else { return b; } }
int Adjust(int flag, int v, int x) { if (flag) { return v + x; } else { return v - x; } }
"""
    for name, body in definitions.items():
        prefix = "serial " if name == "Serial" else ""
        source += f"{prefix}int {name}(int x, int k) {{\n{body}\n}}\n"
    (path / "BlackFrame.gv").write_bytes((Path(__file__).resolve().parents[1] / "Discovery/BlackFrame.gv").read_bytes())
    manifest = dict(assembly="Limits", type="Bench.Limits", sources=["Limits.msf", "BlackFrame.gv"],
                    exports=[*definitions, "Count8", "Detect"], clrImports=[])
    (path / "Limits.msf").write_text(source, encoding="utf-8")
    (path / "Limits.msproj.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    (path / "records.bin").write_bytes(inputs())


def expected():
    """Independent digest of every row, using arbitrary-precision intermediates."""
    results = dict.fromkeys([*cases(), "Count8", "Detect"], 2166136261)
    mask = 2**32 - 1
    for x, k in struct.iter_unpack("<II", inputs()):
        v = x
        for _ in range(14):
            v = (v + k) * k & mask
        n29 = v + k
        n30 = n29 * k & mask
        dark = sum(sample < 32 for sample in struct.pack("<II", x, k))
        percent = 100 * (x % 14401) // 14400
        outputs = dict(Linear32=n30, Linear33=n30 + k, Branch32=n29 if k else x, Branch33=n30 if k else x,
                       Fan64=v + x + k if k else x, Fan66=v + (x + k) * k if k else x,
                       Shared64=31 * x if k else x, Shared66=32 * x if k else x,
                       Base31=n29, Dead32=n29, UnusedDivision=n30, Cross=(n30 if k else x) + n30,
                       Nested=(n30 + x if k else n30 - x) if x else k, Serial=n30,
                       Count8=dark, Detect=percent + 1 if percent >= k % 101 else 0)
        for name, value in outputs.items():
            results[name] = ((results[name] ^ value) * 16777619) & mask
    return results
