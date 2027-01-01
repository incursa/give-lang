# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check Console main with inline, source and pinned pure helpers via ./give."""
from concurrent.futures import ThreadPoolExecutor
from hashlib import sha256
import json
import os
from pathlib import Path
import pty
import select
import shutil
import tty
import subprocess
from tempfile import TemporaryDirectory

GIVE = Path(__file__).resolve().parents[2] / "give"
SAMPLE = GIVE.parent / "examples/learn/ConsoleLibrary"
CLIENTS = ("Show", "Ask", "Report")


def require(ok, detail):
    if not ok:
        raise AssertionError(detail)


def give(*args, data=b"", status=0, error=b"", output=None):
    p = subprocess.run([GIVE, *args], input=data, capture_output=True, timeout=120)
    require(p.returncode == status and (error in p.stderr if error else not p.stderr)
            and (output is None or p.stdout == output), (args, p.returncode, p.stdout, p.stderr))
    return p.stdout


def prompt(options, app):
    # Withhold each line until its complete, unterminated prompt is visible.
    with ThreadPoolExecutor(1) as reader, subprocess.Popen(
        [GIVE, "run", *options, app, "-"], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
        stderr=subprocess.PIPE
    ) as p:
        try:
            for prefix, line in ((b"First: ", b"5\n"), (b"Result: 15\nSecond: ", b"8\n")):
                seen = reader.submit(p.stdout.read, len(prefix)).result(timeout=120)
                require(seen == prefix, (prefix, seen))
                p.stdin.write(line)
                p.stdin.flush()
        finally:
            p.stdin.close()
        require(p.wait(timeout=120) == 0 and p.stdout.read() == b"Total: 23\n" and not p.stderr.read(), app)


def terminal_input(options, app, code, answer, output):
    # The launcher builds and compiles without taking over the program's
    # terminal. No setup bytes on stdin, even on a rejected launch.
    master, slave = pty.openpty()
    try:
        tty.setraw(slave)
        os.write(master, answer + b"next\n")
        result = subprocess.run([GIVE, "run", *options, app, "-"], stdin=slave, capture_output=True,
                                env=dict(os.environ, TERM="xterm-256color"), timeout=120)
        require((result.returncode, result.stdout, bool(result.stderr)) == (code, output, code != 0), result)
        require(not select.select([master], [], [], .1)[0], "Unexpected terminal output")
        require(select.select([slave], [], [], 1)[0] and os.read(slave, 64) == b"next\n", "Lost terminal input")
    finally:
        os.close(master)
        os.close(slave)


def project(folder, name, source):
    path = folder / (name + ".gv")
    path.write_text(source, encoding="utf-8")
    path.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=path.name)))
    return path


def cases(name, inc):
    if name == "Show":
        return [dict(input="", stdout="Starting program...\nHello!\nValue of x: 5\n"
                     f"New value of x: {5+inc}\n", exit=0)]
    if name == "Ask":
        first = f"First: Result: {5+inc}\nSecond: "
        return [dict(input="5\n8\n", stdout=first + f"Total: {3+2*inc}\n", exit=0),
                dict(input="-10\r\n-15\r\n", stdout=f"First: Result: {inc-10}\nSecond: Total: {2*inc-20}\n", exit=0),
                dict(input="2147483638\n8\n", stdout="First: ", failure="Overflow"),
                dict(input="5\n2147483633\n", stdout=first, failure="Overflow")]
    rows = []
    for x in (5, 0, -10, -2147483648, 2147483647-inc, 2147483648-inc, 2147483647):
        line = f"Value of x: {x}\n"
        if x == 2147483647:
            rows.append(dict(input=str(x), stdout=line + "Skipped\n", exit=7))
        elif x + inc > 2147483647:
            rows.append(dict(input=str(x), stdout=line, failure="Overflow"))
        else:
            rows.append(dict(input=str(x), stdout=line + f"New value of x: {x+inc}\n", exit=0))
    return rows


def save(app, rows):
    app.with_suffix(".gv.tests.json").write_text(json.dumps(dict(schema="give.tests.v1", cases=rows)))


def serial_outputs(folder):
    """A serial statement must finish before the next statement can write."""
    supplier = project(folder, "Tools", """namespace Tools;
public record Pair { int first; int second; }
public Pair Get(int n) { return Pair(42, 8 / n); }
""")
    sealed = folder / "tools.json"
    sealed.write_bytes(give("pack", "Tools", supplier))
    pin = sha256(sealed.read_bytes()).hexdigest()
    forms = {
        "Inline": ("", "Get(n).first"),
        "Value": ("int first = Get(n).first;", "first"),
        "Record": ("var pair = Get(n);", "pair.first"),
        "Demanded": ("", "Get(n).second"),
    }
    for serial in (False, True):
        for name, (before, expression) in forms.items():
            qualifier = "serial " if serial else ""
            caller = project(folder, "Desk", f"""namespace Desk;
import Give.Console;
import Tools;

public {qualifier}int main(int n) {{
    Console.WriteLine("Before");
    {before}
    Console.WriteLine("First " + {expression});
    Console.WriteLine("After");
    return 0;
}}
""")
            value = 4 if name == "Demanded" else 42
            success = f"Before\nFirst {value}\nAfter\n"
            if serial or name == "Demanded":
                prefix = "Before\nFirst 42\n" if serial and name == "Inline" else "Before\n"
                zero = dict(input="0", stdout=prefix, failure="DivisionByZero")
            else:
                zero = dict(input="0", stdout=success, exit=0)
            save(caller, [zero, dict(input="2", stdout=success, exit=0)])
            for binding in (("--source", supplier), ("--module", sealed, pin)):
                give("test", *binding, caller, output="PASS Desk.gv · 2 console cases\n".encode())
    print("PASS serial statements, demanded fields and exact Console prefixes from source and pin")


def verify(folder):
    for path in SAMPLE.glob("*.gv*"):
        shutil.copyfile(path, folder / path.name)
    steps = folder / "Steps.gv"
    original = steps.read_text(encoding="utf-8")
    source = ("--source", steps)

    def pack(name):
        path = folder / name
        path.write_bytes(give("pack", "Lesson.Steps", steps))
        return "--module", path, sha256(path.read_bytes()).hexdigest()

    old = pack("first.json")
    require(old[2] == "ad78290d971bb893b28cb2daf6d0c2147b4955560d5715469fc7ed641c65937a", old)
    for name in CLIENTS:
        app = folder / (name + ".gv")
        body = app.read_text(encoding="utf-8").replace("import Lesson.Steps;", "")
        helpers = original.split("\n", 1)[1].replace("public int Advance", "private int Advance")
        inline = project(folder, name + "Self", body + "\n" + helpers)
        rows = cases(name, 10)
        saved = json.loads(app.with_suffix(".gv.tests.json").read_bytes())
        require(saved == dict(schema="give.tests.v1", cases=rows), (name, saved, rows))
        save(inline, rows)
        for caller, options in ((inline, ()), (app, source), (app, old)):
            give("check", *options, caller)
            result = give("test", *options, caller)
            suffix = "case" if len(rows) == 1 else "cases"
            require(result.decode().strip() == f"PASS {caller.name} · {len(rows)} console {suffix}", result)
            if name == "Ask":
                prompt(options, caller)
            elif name == "Report":
                give("run", *options, caller, "-", data=b"2147483647", status=7, output=rows[-1]["stdout"].encode())
                give("run", *options, caller, "-", data=rows[-2]["input"].encode(),
                     status=1, error=b"overflow", output=rows[-2]["stdout"].encode())
            else:
                give("run", *options, caller, output=rows[0]["stdout"].encode())
        print("PASS", name, "inline, source and pinned")

    steps.write_text(original.replace("Twice(5)", "Twice(6)"))
    new = pack("second.json")
    ask = folder / "Ask.gv"
    terminal_input((), folder / "AskSelf.gv", 0, b"5\n8\n", b"First: Result: 15\nSecond: Total: 23\n")
    terminal_input(source, ask, 1, b"2147483647\n", b"First: ")
    terminal_input(old, ask, 0, b"5\n8\n", b"First: Result: 15\nSecond: Total: 23\n")
    terminal_input(("--module", new[1], old[2]), ask, 1, b"", b"")
    for action in ("check", "test", "run"):
        give(action, "--module", new[1], old[2], ask, status=1, error=b"incorrect SHA-256 pin", output=b"")
    for name in CLIENTS:
        app = folder / (name + ".gv")
        give("test", *old, app)
        give("test", *new, app, status=1, error=b"Expected output", output=b"")
        save(app, cases(name, 12))
        for options in (source, new):
            give("test", *options, app)
    print("PASS edited library, stale pins and wrong predictions")

    # Even a dormant hook must be refused before Ask can print a prompt.
    for hook in ("read", "ordered ledger"):
        steps.write_text(original.replace("private int Twice", f"{hook} int Lookup(int n);\nprivate int Twice"))
        give("run", *source, ask, "-", data=b"5\n8\n", status=1, error=b"GV2023", output=b"")
        if hook == "read":
            give("run", *pack("read.json"), ask, "-", data=b"5\n8\n", status=1, error=b"GV2023", output=b"")
    print("PASS no library host access")


if __name__ == "__main__":
    with TemporaryDirectory(prefix="Give console ") as root:
        verify(Path(root))
        serial_outputs(Path(root))
