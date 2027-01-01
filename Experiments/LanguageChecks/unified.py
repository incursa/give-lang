# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise real .gv snapshots, saved plans, malformed inputs and independent engines."""
import json
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]
COMPILER = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
RUNNER = ROOT / "Experiments/RecordRunner/bin/Release/net10.0/RecordRunner.dll"
JS = ROOT / "Experiments/PipelineJS"
NUMERIC = """
require(process.argv[1]);
const fs = require("node:fs");
const read = GiveScalar.read(fs.readFileSync(process.argv[2]));
const bytes = fs.readFileSync(0);
const arg = process.argv[3] === "bytes" ? new Uint8Array(bytes)
    : bytes.length ? BigInt(bytes.toString().trim()) : undefined;
console.log(JSON.stringify(String(read(arg))));
"""


def command(*args, data=b"", fails=False):
    result = subprocess.run(args, input=data, capture_output=True, timeout=30)
    if fails:
        if result.returncode != 1 or result.stdout or not result.stderr:
            raise RuntimeError(f"Expected rejection with no publication: {args} {result}")
        return result.stderr
    if result.returncode:
        raise RuntimeError(f"{args} {result.stderr}")
    return result.stdout


def same(result, expected):
    if json.loads(result) != expected:
        raise ValueError((result, expected))


def check(work):
    source = work / "Case.gv"
    manifest = work / "Case.gv.json"
    manifest.write_text('{"schema":"give.project.v3","source":"Case.gv"}')
    plan = work / "plan.json"
    payload = work / "input"
    runner = ("dotnet", RUNNER, plan, "-")
    numeric = ("node", "-e", NUMERIC, JS / "scalar.js", plan)

    def compile_case(text, fail=None):
        source.write_text(text)
        if fail == "bind":
            command("dotnet", COMPILER, "project-check", source, fails=True)
            command("dotnet", COMPILER, "project-plan", source, fails=True)
            return
        command("dotnet", COMPILER, "project-check", source)
        raw = command("dotnet", COMPILER, "project-plan", source, fails=fail == "plan")
        if fail == "plan":
            if b"GV3000" not in raw:
                raise ValueError(raw)
        else:
            plan.write_bytes(raw)

    for name, data, expected in [
        ("Bill", b"12", "3000"), ("Label", b"12", "3000"),
        ("Projection", b"-4", "-4"), ("Bytes", b"1234", "MTIz"),
        ("Readings", b"-3\n3\n8\njunk\n", ["13"]),
        ("Frames", bytes(range(8)), [["0", "3"], ["1", "11"]])
    ]:
        src = ROOT / f"examples/unified/{name}.gv"
        command("dotnet", COMPILER, "project-check", src)
        plan.write_bytes(command("dotnet", COMPILER, "project-plan", src))
        same(command(*runner, data=data), expected)
        if name in ("Bill", "Projection"):
            same(command(*numeric, data=data), expected)
        if name in ("Readings", "Frames"):
            payload.write_bytes(data)
            for flags in ([], ["--wasm"]):
                same(command("node", JS / "run.cjs", *flags, plan, payload), expected)
            command("dotnet", COMPILER, "compile-plan", "--target", "cil", plan, work / name)

    # A single source-generated graph must preserve dispatch, public tags and lazy payloads.
    publish = """
require(process.argv[1]);
const fs = require("node:fs");
const run = GiveScalar.read(fs.readFileSync(process.argv[2]));
const raw = fs.readFileSync(0, "utf8");
const result = run(process.argv[3] === "text" ? raw : BigInt(raw));
console.log(JSON.stringify(result, (_, x) => typeof x === "bigint" ? String(x) : x));
"""
    for name, kind, cases in [
        ("Charges", "int", [(b"0", "110"), (b"1", "105")]),
        ("Portion", "int", [(b"0", "-1"), (b"5", "20")]),
        ("ParseAmount", "text", [(b"42", dict(ok=True, error=0, value="42")),
                                 (b"bad", dict(ok=False, error=5, value=None))]),
        (None, "int", [(b"0", dict(hasValue=False, value=None)), (b"-2", dict(hasValue=True, value="-20"))])
    ]:
        if name:
            plan.write_bytes(command("dotnet", COMPILER, "project-plan", ROOT / f"examples/give/{name}.gv"))
        else:
            compile_case("IntOption main(int n){return Optional(n,40/n);}")
        for data, expected in cases:
            same(command(*runner, data=data), expected)
            same(command("node", "-e", publish, JS / "scalar.js", plan, kind, data=data), expected)

    # Checked v2 programs can use unified binding without changing their
    # portable plan. Preserve the old explicit profile as an independent path.
    for profile, name in (("records", "Total"), ("segments", "Telemetry"), ("segments", "Packets")):
        sample = ROOT / f"examples/{profile}/{name}.gv"
        source.write_bytes(sample.read_bytes())
        previous = manifest.read_bytes()
        manifest.write_text(json.dumps(dict(schema="give.project.v2", profile=profile, source=source.name)))
        legacy = command("dotnet", COMPILER, "project-plan", source)
        manifest.write_bytes(previous)
        if legacy != command("dotnet", COMPILER, "project-plan", sample):
            raise ValueError(f"Migration changed plan for {name}")

    compile_case("shape Positive{int x;requires Valid;}record Raw{int x;}"
                 "int Valid(int x){return if(0<x){1}else{0};}int Read(Positive p){return p.x;}"
                 "serial int main(int x){var r=Attempt(Read(Raw(x)));return r.error;}")
    for cmd in (runner, numeric):
        same(command(*cmd, data=b"-1"), "4")
        same(command(*cmd, data=b"1"), "0")

    window = ROOT / "examples/give/Window.gv"
    plan.write_bytes(command("dotnet", COMPILER, "project-plan", window))
    for cmd in (runner, numeric):
        for count, expected in [(0, 1), (10, 89), (46, 2971215073), (47, -1), (-1, -3)]:
            same(command(*cmd, data=str(count).encode()), str(expected))
    for before, after in [(b"give.scalar.v3", b"give.scalar.v2"), (b"Field.0", b"Field.1"),
                          (b"state.int.long", b"state.long.int")]:
        raw = command("dotnet", COMPILER, "project-plan", window)
        if before not in raw:
            raise ValueError(before)
        plan.write_bytes(raw.replace(before, after))
        for cmd in (runner, numeric):
            command(*cmd, data=b"0", fails=True)

    # Exercise the actual refinement source and its preconditions on both targets.
    plan.write_bytes(command("dotnet", COMPILER, "project-plan", ROOT / "examples/refinements/Readable.gv"))
    byte_runner = (*numeric, "bytes")
    for cmd in (runner, byte_runner):
        same(command(*cmd, data=bytes([255, 34])), "65314")
        command(*cmd, data=b"a", fails=True)
    compile_case("int main(int n){var a=Attempt(RotateRight(ByteAt(ReplaceByte(Byte(0),0,n),0),1));"
                 "return if(a.ok){a.value}else{0-a.error};}")
    for cmd in (runner, numeric):
        for octet, expected in [(0, 0), (1, -2147483648), (256, -1)]:
            same(command(*cmd, data=str(octet).encode()), str(expected))

    hundred = ROOT / "examples/give/Hundred.gv"
    analysis = json.loads(command("dotnet", COMPILER, "project-analyze", hundred))
    if analysis["result"] != {"min": 500, "max": 500} or not analysis["checks"][0]["proven"]:
        raise ValueError(analysis)
    plan.write_bytes(command("dotnet", COMPILER, "project-plan", hundred))
    for cmd in (runner, numeric):
        same(command(*cmd), "500")
    original = json.loads(plan.read_bytes())
    for field, value in (("schema", "give.scalar.v1"), ("proof", {"skip": True})):
        plan.write_text(json.dumps({**original, field: value}))
        for cmd in (runner, numeric):
            command(*cmd, fails=True)
    plan.write_bytes(command("dotnet", COMPILER, "project-trace", hundred))
    replay = json.loads(command("dotnet", RUNNER, "--trace", plan, "-"))
    adds = [e for e in replay["events"] if e["operation"] == "Add"]
    if (replay["failure"] or replay["truncated"] or len(adds) != 100 or
            any(not e["proven"] or e["iteration"] != i or int(e["value"]) != (i+1)*5 or e["line"] != 6
                for i,e in enumerate(adds))):
        raise ValueError("Fold source or trace mismatch")
    compile_case("long main(long x){return Recover(Require(Narrow(x&1), x+1),-4);}")
    for cmd in (runner, numeric):
        for raw, expected in [(b"1", "2"), (b"2", "-4"), (b"9223372036854775807", "-4")]:
            same(command(*cmd, data=raw), expected)
    compile_case("int main(int x){return Recover((-1 >>> x) & 7,-1);}")
    for cmd in (runner, numeric):
        for raw, expected in [(b"31", "1"), (b"0", "7"), (b"32", "-1"), (b"-1", "-1")]:
            same(command(*cmd, data=raw), expected)
    compile_case("long main(lines x){return Sum(Map(Decode(x,Numbers.Int32),Low));}int Low(int n){return (n>>>1)&7;}")
    payload.write_bytes(b"-1\n8\n")
    for flags in ([], ["--wasm"]):
        same(command("node", JS / "run.cjs", *flags, plan, payload), ["11"])
    same(command(*runner, data=payload.read_bytes()), ["11"])
    command("dotnet", COMPILER, "compile-plan", "--target", "cil", plan, work / "bits")

    # Same shape, different opt-in. Field order differs, the unused field faults.
    signature = "long Get(Value x){return x.n;} long main(){return Get(R(1/0,-4));}"
    for shape in ("shape Value{long n;}record R", "interface Value{long n;}record R implements Value"):
        compile_case(shape + "{int unused;long n;}" + signature)
        same(command(*runner), "-4")
        same(command(*numeric), "-4")
    for text in [
        "interface Value{long n;}record R{int unused;long n;}" + signature,
        "shape Value{int n;}record R{int unused;long n;}" + signature,
        "interface A{int x;}record B implements A{long x;}int main(){return 0;}",
        "interface A{int x;}int main(){var a=A(1);return a.x;}",
        "record A{view x;}int main(){return 0;}",
        "view main(bytes input){return Slice(input,0,0);}",
        "int main(view input){return ByteCount(input);}",
        "int main(int x){return if(x){1}else{Widen(x)};}",
        "long main(lines src){return Sum(Bad(Decode(src,Numbers.Int32)));}ints Bad(ints x){return 1;}",
        "int main(){return 1;}ints Bad(lines x){return Filter(x,Missing);}"
    ]:
        compile_case(text, "bind")
    for text in [
        "long main(int a,int b){return a+b;}",
        "shape R{int x;} int main(R r){return r.x;}",
        "long main(lines src){return Sum(Map(Decode(src,Numbers.Int32),F));}int F(int n){return Narrow(Widen(n));}",
        "long main(lines src){return Sum(Take(Decode(src,Numbers.Int32),if(1){2}else{Count(src)}));}",
        "long main(lines src){return Sum(Take(Take(Decode(src,Numbers.Int32),3),2));}"
    ]:
        compile_case(text, "plan")

    compile_case("long main(long x){return if(x<0){-9223372036854775808}else{Widen(Narrow(x))+2147483648};}")
    for data, expected in [(b"-1", str(-(2**63))), (b"1", str(2**31+1)), (b"2147483648", None)]:
        for cmd in (runner, numeric):
            raw = command(*cmd, data=data, fails=expected is None)
            if expected is not None:
                same(raw, expected)
    doc = json.loads(plan.read_bytes())
    for field, value in (("type", "text"), ("effect", "read"), ("name", "UncheckedAdd")):
        broken = json.loads(json.dumps(doc))
        activity = next(s["activity"] for s in broken["body"]["exports"][0]["plan"]["steps"]
                        if s["activity"]["name"] == "Narrow")
        activity[field] = value
        plan.write_text(json.dumps(broken))
        for cmd in (runner, numeric):
            command(*cmd, data=b"-1", fails=True)

    compile_case("bytes main(bytes b){return Retain(Slice(Slice(b,1,2),2,0));}")
    same(command(*runner, data=b"abc"), "")
    command(*runner, data=b"ab", fails=True)
    compile_case("int main(bytes b){return ByteAt(Slice(b,1,1),0);}")
    same(command(*runner, data=b"\x00\xff"), "255")
    compile_case("bytes main(int n){return Byte(n);}")
    for bad in (b"-1", b"256"):
        command(*runner, data=bad, fails=True)
    # The host-facing record descriptor is part of the graph contract.
    # Exercise both JS proof modes against the exact compiler-produced bytes.
    js_record = """
require(process.argv[1]);
const fs = require("node:fs"), arg = BigInt(fs.readFileSync(0).toString());
const plan = fs.readFileSync(process.argv[2]);
const encode = v => JSON.stringify(v, (_, x) => typeof x === "bigint" ? x.toString()
    : x instanceof Uint8Array ? Buffer.from(x).toString("base64") : x);
const result = [false,true].map(proof => encode(GiveScalar.read(plan, {proof})(arg)));
if (result[0] !== result[1]) throw Error("Divergent JS results");
console.log(result[0]);
"""
    js = ("node", "-e", js_record, JS / "scalar.js", plan)
    pair = "record Pair{int a;long b;}"
    record = {"type": "Pair", "fields": {"a": "7", "b": "4"}}
    failure = {"ok": False, "error": 2, "value": None}
    success = {"ok": True, "error": 0, "value": record}
    for source_text, zero, two in [
        ("Pair main(int x){return Pair(7,8/x);}", None, record),
        ("PairResult main(int x){return Attempt(Pair(7,8/x));}", failure, success),
        ("PairResult Wrap(Pair p){return Attempt(p);}PairResult main(int x){return Wrap(Pair(7,8/x));}",
         failure, success),
        ("Pair main(int x){return Recover(Pair(7,8/x),Pair(10,2/(x-2)));}",
         {"type": "Pair", "fields": {"a": "10", "b": "-1"}}, record),
        ("serial int main(int x){return Resolve(Attempt(Pair(7,8/x)),Good,Bad);}"
         "int Good(Pair p){return p.a;}int Bad(int n){return 0-n;}", "-2", "7"),
        ("Pair main(int x){var r=Attempt(Pair(7,8/x));return r.value;}", None, record),
        ("PairResult main(int x){return Attempt(Pair(7,9223372036854775807+(2-x)));}",
         {"ok": False, "error": 1, "value": None},
         {"ok": True, "error": 0, "value": {"type": "Pair", "fields": {"a": "7", "b": str(2**63-1)}}}),
        ("record Blob{bytes __proto__;text constructor;lines keys;}"
         "Blob main(int x){return Blob(Byte(255),FormatInt(x),SplitLines(FormatInt(x)));}",
         {"type": "Blob", "fields": {"__proto__": "/w==", "constructor": "0", "keys": ["0"]}},
         {"type": "Blob", "fields": {"__proto__": "/w==", "constructor": "2", "keys": ["2"]}})
    ]:
        compile_case(pair + source_text)
        for data, expected in [(b"0", zero), (b"2", two)]:
            for cmd in (runner, js):
                raw = command(*cmd, data=data, fails=expected is None)
                if expected is not None:
                    same(raw, expected)
    for bad in [
        "record Other{int a;long b;}Pair main(){return Recover(Pair(1,2),Other(1,2));}",
        "PairResult main(){return PairResult(1,0,Pair(7,8));}",
        "PairResult main(){return Attempt(Attempt(Pair(7,8)));}",
        "record Other{int a;long b;}int Good(Other o){return o.a;}int Bad(int n){return n;}"
        "int main(){return Resolve(Attempt(Pair(7,8)),Good,Bad);}"
    ]:
        compile_case(pair + bad, "bind")

    compile_case(pair + "PairResult main(int x){return Attempt(Pair(7,8/x));}")
    original = plan.read_text()
    for old, new in [
        ("give.scalar.v5", "give.scalar.v4"), ("PublishRecordResult", "PublishRecord"),
        ("Pair.a.int.b.long", "Pair.a.int.a.long"), ("Pair.a.int.b.long", "Pair.a.int.b.int"),
        ("Pair.a.int.b.long", "Pair.a.int.b.view"), ("Pair.a.int.b.long", "Pair.a.int.1b.long"),
        ("Pair.a.int.b.long", "Pair.a.int"), ("RecordError", "FailureCode")
    ]:
        if old not in original:
            raise ValueError(old)
        plan.write_text(original.replace(old, new))
        for cmd in (runner, js):
            command(*cmd, data=b"2", fails=True)

    manifest.write_text('{"schema":"give.project.v3","profile":"integer","source":"Case.gv"}')
    command("dotnet", COMPILER, "project-check", source, fails=True)


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as folder:
        check(Path(folder))
    print("PASS unified Give projects, field contracts, byte lifetimes, errors, JS/Wasm and .NET")
