# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check Give source, independent model bytes, consumer rejection and legacy pins."""
import importlib.util
import json
import subprocess
import sys
from hashlib import sha256
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from indexing import HERE, LIBRARY, PREVIEW, ROOT, TOOL, check, run, source

HOST = ROOT / "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll"
RUNNER = ROOT / "Experiments/RecordRunner/bin/Release/net10.0/RecordRunner.dll"


def call(plan, rows, scalar=False):
    data = b"".join((json.dumps(dict(id=str(i), entry=entry, args=args)) + "\n").encode()
                    for i, (entry, args, _, _) in enumerate(rows))
    for flags in (["--checked"], []):
        options = ["--scalar", rows[0][0]] if scalar else []
        answers = run("dotnet", HOST, "--serve", plan, *options, "--workers", "4", *flags, data=data)
        remaining = {str(i): row for i, row in enumerate(rows)}
        for line in answers.splitlines():
            reply = json.loads(line)
            entry, args, value, failure = remaining.pop(reply["id"])
            check((reply["value"], reply["failure"], reply["calls"], reply["publication"]) ==
                  (value, failure, [], None), (plan, entry, args, reply, value, failure))
        check(not remaining, ("missing requests", remaining))


def rejected(*args):
    p = subprocess.run(args, cwd=ROOT, capture_output=True, timeout=30)
    check(p.returncode == 1 and not p.stdout and p.stderr and b"Unhandled exception" not in p.stderr,
          (args, p.returncode, p.stdout[:256], p.stderr[:256]))


def pinned(folder):
    # Exact module, linked plan and retained package created before the
    # primitive change, from 159c04a. No part of this old ABI is a primitive.
    old = source(folder, "Prior", """namespace Prior;
public record bit { int value; }
public record char { int value; }
public record sbyte { int value; }
public record byte { int value; }
public record short { int value; }
public record ushort { int value; }
public record uint { int value; }
public record ulong { int value; }
public record BitResult { int v; }
public bit Original(int n) { return bit(n); }
public int Combine(byte a, char b) { return a.value + b.value; }
public int Use(int n) { var bitValue=Original(n); return Combine(byte(bitValue.value),char(1)); }
""")
    client = source(folder, "LegacyClient", """namespace LegacyClient;
import Prior;
public int main(int n){return Use(n)+BitResult(1).v;}
""")
    module = folder / "module.json"
    module.write_bytes(run("dotnet", LIBRARY, "pack", "Prior", old))
    digest = sha256(module.read_bytes()).hexdigest()
    check(digest == "e30730739ad3071968f882e08e5d37ab3c6653832aec58fcfc7473c4ab36c1ce", digest)
    linked, retained = folder / "linked.json", folder / "retained.json"

    def build(pin, consumer):
        linked.write_bytes(run("dotnet", LIBRARY, "link", module, pin, consumer))
        retained.write_bytes(run("dotnet", LIBRARY, "package", "--module", module, pin, consumer))

    build(digest, client)
    check(sha256(linked.read_bytes()).hexdigest() ==
          "8706eeb20b15cda25d8aee60d6bb2ff8cad5c701e506fac7da43288d454b1b11", "old linked plan")
    check(sha256(retained.read_bytes()).hexdigest() ==
          "4898ca7e500912747d560bf31c29b51dbfd08119a96e43724f8eb765f550fa46", "old retained package")
    for plan in [linked, retained]:
        call(plan, [("LegacyClient.main", ["7"], "9", None)], plan == linked)
    # The library means primitive byte, the client has a record of that name.
    lib = source(folder, "Octets", """namespace Octets;
public record Pair { byte low; bit high; char name; }
public byte Succ(byte amount){return amount+1;}
public Pair Make(uint n){return Pair((byte)n, n[0], '🎸');}
public int Lift(int n) {
    var f=(byte octet)=>(int)octet;
    var total = 0;
    for(var k=0;k<1;k++){total=total+f((byte)n);}
    return total;
}
""")
    client = source(folder, "Reader", """namespace Reader;
import Octets;
public record byte { int value; }
public record bit { int value; }
public record char { int value; }
public record uint { int value; }
public int main(int n){
    var p = Make(3);
    return Lift(n) + (int)p.low + (int)p.high + (int)Succ(2) + byte(1).value;
}
""")
    module.write_bytes(run("dotnet", LIBRARY, "pack", "Octets", lib))
    pin = sha256(module.read_bytes()).hexdigest()
    check(json.loads(module.read_bytes())["schema"] == "give.module.v5", pin)
    run("dotnet", LIBRARY, "link", module, digest, client, reject="pin")
    build(pin, client)
    for plan in [linked, retained]:
        check(b"#byte" not in plan.read_bytes(), "internal name in a wire port")
        call(plan, [("Reader.main", ["7"], "15", None), ("Reader.main", ["256"], None, "Overflow")],
             plan == linked)
    for files in ((lib, client), (client, lib)):
        retained.write_bytes(run("dotnet", LIBRARY, "package", *files))
        call(retained, [("Reader.main", ["7"], "15", None)])
    module.write_bytes(module.read_bytes().replace(b"give.module.v5", b"give.module.v4"))
    run("dotnet", LIBRARY, "link", module, sha256(module.read_bytes()).hexdigest(), client, reject="metadata")
    # Even a moved private function with a contextual name cannot rename the
    # primitive type token or change grouping in a different function.
    helper = source(folder, "Private", """namespace Bits;
private int bit(int value){return value & 1;}
public bit Low(int n){return (bit)bit(n);}
""")
    main = source(folder, "Main", """namespace App; import Bits;
public int main(int bit){return (bit)-1+(int)Low(bit);}
""")
    module.write_bytes(run("dotnet", LIBRARY, "pack", "Bits", helper))
    build(sha256(module.read_bytes()).hexdigest(), main)
    for plan in (linked, retained):
        call(plan, [("App.main", ["9"], "9", None)], plan == linked)
    print("PASS exact pre-primitive module, scalar and retained pins, lexical type identity and stale pins")


def direct(folder):
    # Independent compact writer. Type ids 11, 12, 13 are u64, bit and char.
    # The first nominal record has id 14. Neither entry needs a source compiler.
    types = b"\x01\x05Words\x04Edit\x02\x06before\x0c\x05after\x0b"
    header = b"GML\0\x0a" + types + bytes(4) + b"\x02"
    clear = b"\x0eWords.ClearTop" + bytes([1, 1, 11, 14, 6])
    clear += bytes([0,0,2, 91,12,2,1,2, 0,0,0, 86,12,1,4, 93,11,3,1,2,5, 60,14,2,3,6, 7,0])
    scalar = b"\x0cWords.Scalar" + bytes([1,1,0,13,1, 86,13,1,1, 2,0])
    raw = header + clear + scalar
    compact, listing, package, again = [folder / ("direct." + ext) for ext in ("gmb", "gasm", "json", "new.gmb")]
    compact.write_bytes(raw)
    for a, b in ((compact, listing), (listing, package), (package, again)):
        run("dotnet", TOOL, "primitives", a, b)
    check(again.read_bytes() == raw and
          listing.read_bytes() == (HERE.parent / "ModelLanguage/examples/HighBit.gasm").read_bytes(), "direct model")
    rows = []
    for number in (0, 1, 2**63-1, 2**63, 2**64-1):
        expected = dict(type="Edit", fields=dict(before=str(number >> 63), after=str(number % (2**63))))
        rows.append(("Words.ClearTop", [str(number)], expected, None))
    for value in ["-1", "18446744073709551616", "1.0", True, 1]:
        rows.append(("Words.ClearTop", [value], None, "InvalidRequest"))
    for point in (0, 0x41, 0xd7ff, 0xe000, 0x1f3b8, 0x10ffff):
        rows.append(("Words.Scalar", [str(point)], chr(point), None))
    for point in (-1, 0xd800, 0xdfff, 0x110000):
        rows.append(("Words.Scalar", [str(point)], None, "InvalidValue"))
    call(package, rows)
    bad = folder / "bad.gmb"
    destination = folder / "unexpected.gasm"
    for doc in [raw[:4]+b"\x09"+raw[5:], raw[:-1], raw+b"\0",
                raw.replace(bytes([91,12,2,1,2]), bytes([91,2,2,1,2])),
                raw.replace(bytes([93,11,3,1,2,5]), bytes([93,11,3,1,2,4]))]:
        check(doc != raw, "missing mutation")
        bad.write_bytes(doc)
        rejected("dotnet", TOOL, "primitives", bad, destination)
    rejected("dotnet", TOOL, "records", package, destination)
    package.write_bytes(package.read_bytes().replace(b"give.entries.v10", b"give.entries.v9"))
    rejected("dotnet", HOST, "--serve", package)
    check(not destination.exists(), "published an unsupported model")
    # Malformed values remain invalid even if the result never requests them.
    for kind, value in [("char",-1), ("char",55296), ("char",1114112), ("bit",2), ("u8",256), ("i8",-129)]:
        program = "give.model.0 checked.primitives.1\nexport Demo.N(%1: i32) -> i32\n"
        listing.write_text(program + f"  %2: {kind} = const {value}\n  result %1\nend\n")
        rejected("dotnet", TOOL, "primitives", listing, bad.with_suffix(".json"))
    print("PASS handwritten primitive model, two readers, record layout, old profiles and dormant invalid constants")


def replay(folder):
    program = source(folder, "Badge", """record Badge { char letter; ulong id; bit active; }
bit main(Badge value){return value.id[^1] & value.active;}
""")
    descriptor = folder / "trace.json"
    descriptor.write_bytes(run("dotnet", LIBRARY, "project-trace", program))
    def response(letter, digit):
        request = {"type":"Badge","fields":dict(letter=letter,id="18446744073709551615",active=digit)}
        return json.dumps(request, ensure_ascii=False).encode()
    events = run("dotnet", RUNNER, "--trace", descriptor, "-", data=response("🎸", "1"))
    trace = json.loads(events)
    check(trace["failure"] is None and trace["events"][-1]["value"] == "1" and
          ["char U+1F3B8","ulong 18446744073709551615","bit 1"] in [e["fields"] for e in trace["events"]], trace)
    for letter, digit in [("", "1"), ("a\u0301","1"), ("😄", 1), ("A", True), ("B", "2")]:
        p = subprocess.run(["dotnet", RUNNER, "--trace", descriptor, "-"], cwd=ROOT,
                           input=response(letter, digit), capture_output=True, timeout=30)
        check(p.returncode==1 and not p.stdout and p.stderr and b"Unhandled" not in p.stderr, (letter,digit,p))
    replay_file = folder / "recording.json"
    replay_file.write_bytes(events)
    run("node", HERE.parent / "Editor/tests/giveReplay.cjs", program, replay_file)
    print("PASS trace through editor adapter and exact typed input including an unused Unicode scalar")


def browser(folder):
    words = ["sbyte", "byte", "short", "ushort", "int", "uint", "long", "ulong"]
    plans = []
    cases = {word: """record Edit { WORD word; int i; bit digit; }
public string main(Edit e) {
    var n = e.word;
    var old = n;
    n[e.i] = e.digit;
    var restored = n.WithBit(^(WIDTH-e.i), old[e.i]);
    var inverse = ~e.digit ^ 1;
    return $"{old[e.i]} {n} {restored} {inverse} {old >> e.i} {old >>> e.i} {old << e.i} {RotateRight(old, e.i)}";
}""".replace("WORD", word).replace("WIDTH", str(8 << (i // 2))) for i, word in enumerate(words)}
    cases.update({
        "Character": """public string main(char c) {
    var order = if(c < '🎸'){0}else{if(c=='🎸'){1}else{2}};
    return $"{order} {c} {(int)c} {(char)(int)c}";
}""",
        "FromInt": "public char main(int n){return (char)n;}",
        "FromWide": "public bit main(ulong i){return 0x8000_0000_0000_0000UL[^i];}",
        "Math": "public ulong main(ulong n){return n*n;}",
        "Choice": "public bit main(int n){return if(n < 0){0}else{(bit)n};}",
        "Loop": """public byte main(byte x){
    var a=(byte)0;
    for(var i=0;i<8;i++){a[^i+1]=x[i];}
    return a;
}""",
    })
    for name, code in cases.items():
        path = source(folder, name, "namespace Test;\n"+code)
        plan = folder / (name+".plan")
        plan.write_bytes(run("dotnet", LIBRARY, "project-plan", path))
        plans.append(plan)
    print(run("node", HERE / "primitives.cjs", *plans).decode().strip())


def bundles(folder):
    spec = importlib.util.spec_from_file_location("tools", PREVIEW)
    tools = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(tools)
    for name, body, cases in [
            ("High", "public ulong main(ulong n){var x=n;x[^1]=0;return x;}",
             [dict(input="18446744073709551615", value="9223372036854775807")]),
            ("Scalar", "public char main(int n){return (char)n;}",
             [dict(input="127928", value="🎸"), dict(input="55296", failure="InvalidValue")]),
            ("OldValue", "public int main(int n){return n;} private bit Unused(ulong x){return x[0];}",
             [dict(input="5", value="5")]),
            ("Status", 'import Give.Console;public int main(ulong n){ Console.WriteLine($"{n}"); return (int)n[0]; }',
             [dict(input="18446744073709551615", stdout="18446744073709551615\n", exit=1)])]:
        path = source(folder, name, "namespace Trial;\n"+body, cases)
        archive = folder / (name+".zip")
        run(sys.executable, PREVIEW, "bundle", path, archive)
        run(sys.executable, PREVIEW, "verify", archive)
        with ZipFile(archive) as z:
            inputs = {k:z.read(k) for k in z.namelist() if k not in ("plan.json","bundle.json")}
            plan = z.read("plan.json")
            check(json.loads(z.read("bundle.json"))["schema"] == "give.bundle.v13", name)
        if name == "OldValue":
            check(json.loads(plan)["schema"] == "give.scalar.v1", "source capability changed old plan tag")
        bad = folder / f"{name}.old.zip"
        bad.write_bytes(tools.bundle(path.name, inputs, plan, "give.bundle.v12"))
        run(sys.executable, PREVIEW, "verify", bad, reject="give verify failed")
        for mode in ("--legacy-text", "--rebuild-original"):
            run("dotnet", LIBRARY, "project-plan", mode, path, reject="GV2076")
    print("PASS v13 source bundle checks, legacy modes, dormant syntax, Unicode and console status")


if __name__ == "__main__":
    with TemporaryDirectory() as work:
        root = Path(work)
        pinned(root)
        direct(root)
        bundles(root)
        browser(root)
        replay(root)
