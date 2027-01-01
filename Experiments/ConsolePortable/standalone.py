# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run each published Console fixture with only its executable in the folder."""
from pathlib import Path
import os
import shutil
import subprocess
import sys
import tempfile
import threading

root = Path(sys.argv[1]).resolve()
family = "\U0001f469\U0001f3fd\u200d\U0001f4bb"
name = family + "e\u0301"
wasi = "--wasi" in sys.argv
binary = "GiveConsole.wasm" if wasi else ("GiveApp.exe" if os.name == "nt" else "GiveApp")
runner = [shutil.which("node"), "--no-warnings", Path(__file__).resolve().with_name("run-wasi.mjs")] if wasi else []


def check(program, data, output, code=0, error="", *args):
    with tempfile.TemporaryDirectory(dir=root) as directory:
        image = shutil.copy2(root / program / binary, directory)
        result = subprocess.run([*runner, image, *args], input=data, capture_output=True,
                                cwd=directory, env=dict(os.environ, PATH="", TERM="xterm"), timeout=15)
        actual = result.returncode, result.stdout, result.stderr
        expected = code, output.encode(), error.encode()
        if actual != expected:
            raise AssertionError((program, actual, expected))


check("Measure", b"", "", 3, "", name)
check("Measure", b"", "", 1, "InvalidValue\n", "x\t")
check("Welcome", name.encode() + b"\r\n", f"Name? {name}\nCharacters: 2\nCells: 3\n")
check("Welcome", b"\n", "Name? \nCharacters: 0\nCells: 0\n")
check("Welcome", b"", "Name? No input\n", 1)
check("Welcome", b"\xff", "Name? ", 1, "InvalidValue\n")
check("Welcome", b"a\tb\n", "Name? ", 1, "InvalidValue\n")
check("Details", b"Arest\rignored", f"false\nfalse\nfalse\n42\n{family}\n65\nrest\n")
check("Details", b"", f"false\nfalse\nfalse\n42\n{family}\n-1\n", 1, "InvalidValue\n")
# Leave stdin open. Waiting for a byte after CR would deadlock this exchange.
with subprocess.Popen([*runner, root / "Welcome" / binary], stdin=subprocess.PIPE,
                      stdout=subprocess.PIPE, stderr=subprocess.PIPE) as child:
    timeout = threading.Timer(15, child.kill)
    timeout.start()
    try:
        if child.stdout.read(6) != b"Name? ":
            raise AssertionError("Missing prompt before input")
        child.stdin.write(b"A\r")
        child.stdin.flush()
        if child.wait() or child.stdout.read() != b"A\nCharacters: 1\nCells: 1\n" or child.stderr.read():
            raise AssertionError("Bare CR did not complete the exchange")
    finally:
        timeout.cancel()
        if child.poll() is None:
            child.kill()
print("PASS 9 isolated Console cases and live prompt", "WASI" if wasi else "native")
