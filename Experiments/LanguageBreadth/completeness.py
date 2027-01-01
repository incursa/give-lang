# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run with python3 Experiments/LanguageBreadth/completeness.py and the .NET 10 SDK.

Exercise Give v3 source via the package and serve commands. Numbers on the wire
are decimal strings. The expected arithmetic below uses unbounded Python ints.
Mandatory rows fail on a mismatch. Known gaps are printed separately. Use
--require-updates and --require-foreach to make those findings fail the run.
This checks retained packages on .NET. It does not certify editor or target parity.
"""
import argparse
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[2]
LIB = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
HOST = ROOT / "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll"


def run(*args, data=b"", reject=None, allow=()):
    result = subprocess.run(["dotnet", *args], cwd=ROOT, capture_output=True, input=data, timeout=120)
    if result.returncode == 0 and not result.stderr and not reject:
        return result.stdout
    codes = (reject,) if reject else allow
    if result.returncode == 1 and not result.stdout and any(
            f": error {code}:".encode() in result.stderr for code in codes):
        return None
    raise AssertionError((args, codes, result.returncode, result.stderr[:800], result.stdout[:120]))


def compile_source(folder, source, reject=None, allow=()):
    path = folder / "Cases.gv"
    path.write_text("namespace Cases;\n" + source + "\n", encoding="utf-8")
    path.with_suffix(".gv.json").write_text(json.dumps({"schema": "give.project.v3", "source": path.name}))
    return run(LIB, "package", path, reject=reject, allow=allow)


def exercise(folder, label, package, cases, *, observation=False):
    plan = folder / "cases.json"
    plan.write_bytes(package)
    frames = []
    expected = {}
    for i, (name, args, value, failure) in enumerate(cases):
        frames.append(json.dumps(dict(id=str(i), entry="Cases." + name, args=args)))
        expected[str(i)] = (value, failure)
    data = ("\n".join(frames) + "\n").encode()
    for mode in [[], ["--checked"]]:
        answers = run(HOST, "--serve", plan, "--workers", "1", *mode, data=data)
        pending = expected.copy()
        for line in answers.splitlines():
            reply = json.loads(line)
            key = reply["id"]
            wanted = pending.pop(key)
            if (type(reply["value"]) is not type(wanted[0]) or (reply["value"], reply["failure"]) != wanted
                    or reply["calls"] != [] or reply["publication"] is not None):
                raise AssertionError((label, mode, frames[int(key)], wanted, reply))
        if pending:
            raise AssertionError((label, "missing replies", list(pending)[:5]))
    status = "OBSERVED" if observation else "PASS"
    print(f"{status} {label} — {len(cases)} requests each in guided and checked execution")


def integers(folder):
    code = []
    rows = []
    for width, signed, unsigned in [(8, "sbyte", "byte"), (16, "short", "ushort"),
                                    (32, "int", "uint"), (64, "long", "ulong")]:
        for kind in (signed, unsigned):
            low = -(1 << (width - 1)) if kind == signed else 0
            high = low + (1 << width) - 1
            code.append(f"""
public {kind} Next_{kind}({kind} n) {{ return n + 1; }}
public {kind} Prior_{kind}({kind} n) {{ return n - 1; }}
public bit FromEnd_{kind}({kind} n, int distance) {{ return n[^distance]; }}
public {kind} Set_{kind}({kind} n, int i) {{ var word = n; word[i] = 1; return word; }}
public string Edit_{kind}({kind} n, int i) {{
    var word = n;
    var old = word;
    word[i] = ~word[i];
    var restored = word.WithBit(i, old[i]);
    return $"{{old}} {{word}} {{restored}} {{old[0]}} {{old[^1]}}";
}}""")
            for n in (low, high, 1):
                for name, value in [("Next_", n + 1), ("Prior_", n - 1)]:
                    fits = low <= value <= high
                    rows.append((name + kind, [str(n)], str(value) if fits else None, None if fits else "Overflow"))
                # An invalid read on the RHS of Edit could hide an unchecked write.
                for i in (-1, width):
                    rows.append(("Set_" + kind, [str(n), str(i)], None, "Bounds"))
                for i in range(-1, width + 1):
                    # XOR with an unbounded negative value would preserve the old sign.
                    # Decode the toggled fixed-width representation independently.
                    bits = n % (1 << width)
                    ok = 0 <= i < width
                    changed = ((bits ^ (1 << i)) - low) % (1 << width) + low if ok else None
                    snapshot = f"{n} {changed} {n} {bits & 1} {bits >> (width - 1)}"
                    rows.append(("Edit_" + kind, [str(n), str(i)], snapshot if ok else None,
                                 None if ok else "Bounds"))
                    rows.append(("FromEnd_" + kind, [str(n), str(width - i)], str((bits >> i) & 1) if ok else None,
                                 None if ok else "Bounds"))
    code.append("""
public long Combined(uint a, int b) { return a + b; }
public int Wide(byte a) { return (int)a + 1; }
public int Late(byte a) { return a + 1; }
public ulong Checked(long n) { return (ulong)n; }
""")
    rows.extend([("Combined", ["4294967295", "-2"], "4294967293", None),
                 ("Wide", ["255"], "256", None), ("Late", ["255"], None, "Overflow"),
                 ("Checked", ["-1"], None, "Overflow"), ("Checked", ["5"], "5", None)])
    exercise(folder, "V05 E17", compile_source(folder, "\n".join(code)), rows)


def scalars(folder):
    code = r"""
public char Symbol(int n) { return (char)n; }
public string Label(char c) { return $"{c} {(int)c} {c == '🎸'} {c == '\U0001F3B8'}"; }
public bit Digit(int n) { return (bit)n; }
public bit Flip(bit b) { return b ^ 1; }
public bool Enabled(bit b) { return b == 1; }
public bit Safe(int index) { return if (index < 0) { 0 } else { 1U[index] }; }
"""
    rows = []
    for n in (0, 0x41, 0xd7ff, 0xe000, 0x1f3b8, 0x10ffff):
        same = str(n == 0x1f3b8).lower()
        rows.extend([("Symbol", [str(n)], chr(n), None),
                     ("Label", [chr(n)], f"{chr(n)} {n} {same} {same}", None)])
    for n in (-1, 0xd800, 0xdfff, 0x110000):
        rows.append(("Symbol", [str(n)], None, "InvalidValue"))
    for n in (0, 1):
        rows.extend([("Digit", [str(n)], str(n), None), ("Flip", [str(n)], str(1 - n), None),
                     ("Enabled", [str(n)], bool(n), None)])
    rows.extend([("Digit", ["2"], None, "Overflow"), ("Digit", ["-1"], None, "Overflow"),
                 ("Safe", ["-1"], "0", None), ("Safe", ["32"], None, "Bounds")])
    exercise(folder, "V07 V14 E17", compile_source(folder, code), rows)


def rejections(folder):
    cases = [
        ("MS5109", "byte main(int n) { return 256; }"),
        ("MS5108", "long main(long a, ulong b) { return a + b; }"),
        ("GV2070", r"char main(int n) { return '\uD800'; }"),
        ("GV2070", r"char main(int n) { return 'e\u0301'; }"),
        ("MS5109", "bool main(bit b) { return b; }"),
        ("MS5109", "bit main(bool b) { return b; }"),
        ("MS5109", "bit main(int n) { return 2; }"),
        ("GV2043", "int main(int n) { n[0] = 1; return n; }"),
        ("GV2074", "int main(int n) { var x = n; x[0] = true; return x; }"),
    ]
    for diagnostic, declaration in cases:
        compile_source(folder, "public " + declaration, reject=diagnostic)
    print(f"PASS V05 V07 V14 E17 — {len(cases)} rejected programs with expected diagnostic codes")


def substitutions(folder):
    # First substitute equal values. Then vary the input so an ignored
    # assignment or a reversed conditional cannot accidentally pass.
    kinds = [("byte", "170", "170", "9"), ("bit", "1", "1", "0"), ("char", "'🎸'", "🎸", "Q"),
             ("int", "42", "42", "-6"), ("string", '"tea"', "tea", "café"), ("bool", "true", True, False)]
    for kind, literal, value, other in kinds:
        fixed = [literal, "Fixed"]
        if kind == "bit":
            fixed.append("3[0]")
        choice = "if (choose) { input } else { Fixed }"
        expressions = fixed + ["input", "inferred", "typed", "box.item", "box.Get()", "Echo(input)", "(input)", choice]
        code = [f"""
const {kind} Fixed = {literal};
record Box {{
    {kind} item;
    operation {kind} Get() {{ return self.item; }}
}}
{kind} Echo({kind} arg) {{ return arg; }}
"""]
        rows = []
        for i, expr in enumerate(expressions):
            for usage, body in [("Result", f"return {expr};"),
                                ("Argument", f"return Echo({expr});"),
                                ("Field", f"return Box({expr}).Get();"),
                                ("Assign", f"{kind} x = initial; x = {expr}; return x;")]:
                name = f"{usage}{i}"
                code.append(f"""
public {kind} {name}({kind} input, {kind} initial, bool choose) {{
    var inferred = input;
    {kind} typed = input;
    var box = Box(input);
    {body}
}}""")
                rows.append((name, [value, other, True], value, None))
                for choose in (False, True):
                    expected = value if expr in fixed or (expr == choice and not choose) else other
                    rows.append((name, [other, value, choose], expected, None))
        exercise(folder, f"E01 {kind} {len(expressions)} producers × 4 consumers",
                 compile_source(folder, "\n".join(code)), rows)


def locals_and_loops(folder):
    code = []
    rows = []
    for spelling in ("int", "var"):
        code.append(f"""
public int Sum_{spelling}(int n) {{
    {spelling} sum = 0;
    for ({spelling} i = 0; i < n; i++) {{
        {{ var price = i + 1; sum = sum + price; }}
    }}
    return sum;
}}
public string Change_{spelling}(int n) {{
    {spelling} x = n;
    var before = (int extra) => x + extra;
    if (n > 0) {{ {{ var delta = 1; x = x + delta; }} }}
    else {{ var delta = 2; x = x - delta; }}
    return $"{{before(0)}} {{x}}";
}}""")
        for n in (-2, 0, 1, 5):
            rows.append(("Sum_" + spelling, [str(n)], str(sum(range(1, n + 1))), None))
            rows.append(("Change_" + spelling, [str(n)], f"{n} {n + 1 if n > 0 else n - 2}", None))
    exercise(folder, "E03 N04 loop headers, blocks and captures", compile_source(folder, "\n".join(code)), rows)
    bad = [
        ("GV2043", "n = n + 1; return n;"),
        ("GV2043", "var x = n; var f = (int a) => { x = a; return x; }; return f(1);"),
        ("MS5104", "var x = n; { var x = 1; } return x;"),
        ("MS5105", "{ var x = n; } return x;"),
        ("MS5109", "int x = n; x = true; return x;"),
        ("GV2035", "for (int i = 0; i < n; i++) { i = i + 1; } return n;"),
    ]
    for diagnostic, body in bad:
        compile_source(folder, "public int main(int n) { " + body + " }", reject=diagnostic)
    print(f"PASS E03 N04 — {len(bad)} rejected assignments and scope violations")


def foreach_annotations(folder):
    # A text loop yields Unicode scalars. A loop over encoded bytes yields
    # integer octets. Do not silently discard an explicit item annotation.
    last = "public char main(string s) { char r = '?'; foreach (TYPE c in s) { r = c; } return r; }"
    total = "public int main(string s) { int r = 0; foreach (TYPE b in Utf8(s)) { r = r + b; } return r; }"
    samples = ["", "A", "a🎸", "e\u0301"]
    chars = [("main", [s], s[-1:] or "?", None) for s in samples]
    octets = [("main", [s], str(sum(s.encode("utf-8"))), None) for s in samples]
    for kind in ("var", "int"):
        exercise(folder, f"foreach {kind} over UTF-8", compile_source(folder, total.replace("TYPE", kind)), octets)
    exercise(folder, "foreach var over text", compile_source(folder, last.replace("TYPE", "var")), chars)
    gaps = []
    explicit = compile_source(folder, last.replace("TYPE", "char"), allow=("GV2033",))
    if explicit is None:
        gaps.append("foreach (char c in s) rejected for string s. Use var.")
    else:
        exercise(folder, "foreach char over text", explicit, chars)
    mismatch = compile_source(folder, last.replace("TYPE", "int"), allow=("GV2034", "MS5109", "GV2033"))
    if mismatch is not None:
        exercise(folder, "scalar despite int annotation", mismatch, chars, observation=True)
        gaps.append("foreach (int c in s) uses char for string s. Use var or iterate over Utf8(s) for bytes.")
    return gaps


def updates(folder):
    # On older compilers identify missing statement syntax. On newer builds
    # require execution, including checked overflow, negative division and
    # grouping the entire RHS. The long spelling remains a mandatory control.
    inputs = [-2147483648, -7, 0, 7, 2147483647]
    cases = [
        ("x++", "x + 1", ["-2147483647", "-6", "1", "8", None]),
        ("x--", "x - 1", [None, "-8", "-1", "6", "2147483646"]),
        ("x += 2", "x + 2", ["-2147483646", "-5", "2", "9", None]),
        ("x -= 2", "x - 2", [None, "-9", "-2", "5", "2147483645"]),
        ("x *= 1 + 2", "x * (1 + 2)", [None, "-21", "0", "21", None]),
        ("x /= 2", "x / 2", ["-1073741824", "-3", "0", "3", "1073741823"]),
        ("x %= 2", "x % 2", ["0", "-1", "0", "1", "1"]),
    ]
    missing = []
    controls = []
    rows = []
    for i, (short, expr, values) in enumerate(cases):
        sample = "public int main(int n) { var x = n; " + short + "; return x; }"
        name = f"Explicit{i}"
        controls.append(f"public int {name}(int n) {{ int x = n; x = {expr}; return x; }}")
        vectors = [([str(n)], result, "Overflow" if result is None else None)
                   for n, result in zip(inputs, values)]
        rows.extend((name, *v) for v in vectors)
        package = compile_source(folder, sample, allow=("MS2003",))
        if package is None:
            missing.append(f"MS2003 {sample}  Use x = {expr};")
        else:
            exercise(folder, short, package, [("main", *v) for v in vectors])
            # A statement spelling must not confer write permission on a parameter.
            compile_source(folder, f"public int main(int x) {{ {short}; return x; }}", reject="GV2043")
    exercise(folder, "explicit assignments", compile_source(folder, "\n".join(controls)), rows)
    return missing


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--require-updates", action="store_true", help="fail on unsupported standalone updates")
    parser.add_argument("--require-foreach", action="store_true", help="require accurate text item annotations")
    args = parser.parse_args()
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(dir=ROOT / "tmp", prefix="Completeness ") as work:
        folder = Path(work)
        feed = folder / "empty"
        feed.mkdir()
        for project in ("Library", "RequestHost"):
            run("build", f"Experiments/{project}", "-c", "Release", "-m:2", "-nr:false",
                "-p:NuGetAudit=false", f"-p:RestoreSources={feed}", "-v:q")
        integers(folder)
        scalars(folder)
        rejections(folder)
        substitutions(folder)
        locals_and_loops(folder)
        loops = foreach_annotations(folder)
        statements = updates(folder)
        print(f"Open probes — {len(loops)} foreach annotations, {len(statements)} standalone updates")
        for gap in loops + statements:
            print("GAP", gap)
        if (loops and args.require_foreach) or (statements and args.require_updates):
            raise SystemExit("Required syntax has unresolved gaps.")


if __name__ == "__main__":
    main()
