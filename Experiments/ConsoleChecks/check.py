# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise actual CLI pipes. Never send an answer before observing the prompt."""
import os
from pathlib import Path
import select
import subprocess
import tempfile

here = Path(__file__).resolve().parent
give = here.parents[1] / "give"
source = here / "Prompt.gv"


def require(ok, detail):
    if not ok:
        raise RuntimeError(detail)


def expect(stream, text):
    pending = text.encode()
    while pending:
        require(select.select([stream], [], [], 60)[0], f"Timed out waiting for {pending!r}")
        data = os.read(stream.fileno(), len(pending))
        require(data and pending.startswith(data), (data, pending))
        pending = pending[len(data):]


def run(*args, data=b""):
    return subprocess.run([give, *args], input=data, capture_output=True, timeout=90)


with subprocess.Popen([give, "run", source, "-"], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                      stderr=subprocess.PIPE, bufsize=0) as child:
    try:
        expect(child.stdout, "Name? ")
        child.stdin.write("José🙂\r".encode())
        expect(child.stdout, "Count? ")
        child.stdin.write(b"\n7\n")
        expect(child.stdout, "José🙂: 7")
        # Neither the first bare CR nor the last LF should wait for EOF.
        require(child.wait(timeout=10) == 0, "Interactive session failed")
        require(child.stdout.read() == child.stderr.read() == b"", "Unexpected suffix or diagnostic")
    finally:
        if child.poll() is None:
            child.kill()

for args in [(), (os.devnull,), ("-",)]:
    result = run("run", source, *args, data=b"unused\n1" if args != ("-",) else b"")
    require(result.returncode == 1 and result.stdout == b"Name? " and b"end of input" in result.stderr, result)

with tempfile.TemporaryDirectory() as work:
    path = Path(work) / "data"
    path.write_bytes(b"file\r42")
    result = run("run", source, path, data=b"stdin\n1")
    require((result.returncode, result.stdout, result.stderr) == (0, b"Name? Count? file: 42", b""), result)
    result = run("run-plan", here / "Legacy.json", "-", data=b"unchanged\r\n")
    require((result.returncode, result.stdout, result.stderr) == (3, b"unchanged\r\n\n", b""), result)
# Use one redirection for a failed command and the following writer.
# The failure still owns the exact two prompts and leaves the remaining input for its caller.
with tempfile.TemporaryFile(buffering=0) as incoming, tempfile.TemporaryFile(buffering=0) as outgoing:
    incoming.write(b"name\n256\nremaining\n")
    incoming.seek(0)
    outgoing.write(b"before\n")
    fault = subprocess.run([give, "run", source, "-"], stdin=incoming, stdout=outgoing,
                           stderr=subprocess.PIPE, timeout=90)
    require(fault.returncode == 1 and fault.stderr, fault)  # Fault category is checked by the saved cases.
    outgoing.write(b"after\n")
    outgoing.seek(0)
    require(outgoing.read() == b"before\nName? Count? after\n", "lost Console failure prefix")
    require(incoming.read() == b"remaining\n", "failure consumed unused input")

result = run("test", source)
require(result.returncode == 0 and b"6 console cases" in result.stdout, result)
print("PASS prompts, flush, EOF, whole-input compatibility, files and exact output")
