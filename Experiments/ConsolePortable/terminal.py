# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check the actual process profile under a pseudo-terminal and a pipe."""
import select
import os
from pathlib import Path
import pty
import subprocess
import sys
import tempfile
import tty

runner = Path(__file__).resolve().parent.parent / "RecordRunner/bin/Release/net10.0/RecordRunner.dll"
command = ["dotnet", runner, Path(sys.argv[1]) / "Details.json", "-"]


def check(term, no_color, style, color, styled, *, redirect_in=False, redirect_out=False):
    env = dict(os.environ, TERM=term, NO_COLOR=no_color)
    master, slave = pty.openpty()
    try:
        tty.setraw(slave)
        data = "🙂x\n".encode()
        if not redirect_in:
            os.write(master, data)
        result = subprocess.run(command, env=env, stdin=None if redirect_in else slave,
                                input=data if redirect_in else None,
                                stdout=subprocess.PIPE if redirect_out else slave,
                                stderr=subprocess.PIPE, timeout=10)
        output = bytearray(result.stdout or b"")
        while select.select([master], [], [], 0.1)[0]:
            block = os.read(master, 4096)
            if not block:
                break
            output.extend(block)
        interactive = "false" if redirect_in or redirect_out else "true"
        expected = f"{style}\n{color}\n{interactive}\n{styled}\n👩🏽‍💻\n128578\nx\n".encode()
        if result.returncode or result.stderr or output != expected:
            raise RuntimeError((result, output, expected))
    finally:
        os.close(master)
        os.close(slave)


check("xterm-256color", "", "true", "true", "\x1b[1;4;31;47m42\x1b[0m")
check("xterm-256color", "1", "true", "false", "\x1b[1;4m42\x1b[0m")
check("dumb", "", "false", "false", "42")
check("xterm-256color", "", "true", "true", "\x1b[1;4;31;47m42\x1b[0m", redirect_in=True)
check("xterm-256color", "", "false", "false", "42", redirect_out=True)
pipe = subprocess.run(command, env=dict(os.environ, TERM="xterm", NO_COLOR=""),
                      input="🙂x\n".encode(), capture_output=True, timeout=10)
if pipe.returncode or pipe.stderr or pipe.stdout != "false\nfalse\nfalse\n42\n👩🏽‍💻\n128578\nx\n".encode():
    raise RuntimeError(pipe)


def shared_streams():
    # A child which preads/pwrites without advancing the shared cursor
    # can appear correct in a standalone capture. Keep both ends open.
    first, second, rest = "🙂x\n".encode(), "🙂y\n".encode(), b"next\n"
    prefix = "false\nfalse\nfalse\n42\n👩🏽‍💻\n128578\n".encode()
    with tempfile.TemporaryFile(buffering=0) as source, tempfile.TemporaryFile(buffering=0) as sink:
        source.write(b"skip\n" + first + second + rest)
        source.seek(5)
        sink.write(b"before\n")
        for row in (b"x", b"y"):
            result = subprocess.run(command, stdin=source, stdout=sink, stderr=subprocess.PIPE, timeout=10)
            if result.returncode or result.stderr:
                raise RuntimeError((row, result))
            sink.write(b"after\n")
        sink.seek(0)
        expected = b"before\n" + prefix + b"x\nafter\n" + prefix + b"y\nafter\n"
        if sink.read() != expected or source.read() != rest:
            raise RuntimeError("Console operations did not advance shared file offsets exactly")

    # A pipe cannot seek unread input back into the kernel. A later
    # command must still see everything beyond the requested line.
    r, w = os.pipe()
    with os.fdopen(r, "rb", buffering=0) as pipe:
        with os.fdopen(w, "wb", buffering=0) as writer:
            writer.write(first + rest)
        result = subprocess.run(command, stdin=pipe, capture_output=True, timeout=10)
        if result.returncode or result.stderr or result.stdout != prefix + b"x\n" or pipe.read() != rest:
            raise RuntimeError("Console consumed data for the next pipe reader")


prompt = ["dotnet", runner, Path(sys.argv[1]) / "Prompt.json", "-"]


def mixed_faults():
    # Capture an independent plain diagnostic as the locale-specific oracle.
    data = b"reader\n256\n"
    env = dict(os.environ, TERM="xterm-256color", NO_COLOR="")
    plain = subprocess.run(prompt, env=env, input=data, capture_output=True, timeout=10)
    if plain.returncode != 1 or plain.stdout != b"Name? Count? " or not plain.stderr or b"\x1b" in plain.stderr:
        raise RuntimeError(plain)
    for inp, out, err in ((True, False, False), (True, True, False), (True, False, True),
                          (False, True, False), (False, False, True), (True, True, True)):
        master, slave = pty.openpty()
        try:
            tty.setraw(slave)
            if inp:
                os.write(master, data + b"next\n")
            with tempfile.TemporaryFile(buffering=0) as sink:
                sink.write(b"before\n")
                result = subprocess.run(prompt, env=env, stdin=slave if inp else None,
                                        input=None if inp else data, stdout=slave if out else sink,
                                        stderr=slave if err else sink, timeout=10)
                sink.write(b"after\n")
                sink.seek(0)
                disk = sink.read()
            term = bytearray()
            while select.select([master], [], [], 0.1)[0]:
                term.extend(os.read(master, 4096))
            if (result.returncode != 1 or term != (plain.stdout if out else b"") + (plain.stderr if err else b"")
                    or disk != b"before\n" + (b"" if out else plain.stdout) + (b"" if err else plain.stderr) + b"after\n"):
                raise RuntimeError((inp, out, err, term, disk, result))
            if inp and (not select.select([slave], [], [], 1)[0] or os.read(slave, 16) != b"next\n"):
                raise RuntimeError("Console read past the failing line on a terminal")
        finally:
            os.close(master)
            os.close(slave)


def line_handoff():
    # A CR completes the read without waiting for the next byte. Only
    # another demand in this same invocation can consume its paired LF.
    for ending in (b"\n", b"\r", b"\r\n"):
        for count, status in ((b"7", 0), (b"256", 1)):
            tail = "Ω\n".encode()
            data = b"A" + ending + count + ending + tail
            expected = (b"\n" if ending == b"\r\n" else b"") + tail
            prefix = b"Name? Count? " + (b"" if status else b"A: 7")

            def check_handoff(reader):
                result = subprocess.run(prompt, stdin=reader, capture_output=True, timeout=10)
                if (result.returncode != status or result.stdout != prefix or bool(result.stderr) != bool(status)
                        or reader.read() != expected):
                    raise RuntimeError((ending, count, result))

            with tempfile.TemporaryFile(buffering=0) as reader:
                reader.write(data)
                reader.seek(0)
                check_handoff(reader)
            r, w = os.pipe()
            with os.fdopen(r, "rb", buffering=0) as reader:
                with os.fdopen(w, "wb", buffering=0) as writer:
                    writer.write(data)
                check_handoff(reader)


def broken_output():
    # Fail the second write while keeping the input pipe open. The Count
    # prompt must not lead to a blocked read or consume the following line.
    r, w = os.pipe()
    with os.fdopen(r, "rb", buffering=0) as source, os.fdopen(w, "wb", buffering=0) as writer:
        with subprocess.Popen(prompt, stdin=source, stdout=subprocess.PIPE, stderr=subprocess.PIPE) as child:
            try:
                if not select.select([child.stdout], [], [], 10)[0] or child.stdout.read(6) != b"Name? ":
                    raise RuntimeError("Expected first prompt")
                child.stdout.close()
                writer.write(b"reader\n42\n")
                if child.wait(timeout=10) != 1 or b"Console write failed" not in child.stderr.read():
                    raise RuntimeError("Lost output pipe was not reported")
                if not select.select([source], [], [], 1)[0] or source.read(3) != b"42\n":
                    raise RuntimeError("Read after a failed prompt")
            finally:
                if child.poll() is None:
                    child.kill()


shared_streams()
mixed_faults()
line_handoff()
broken_output()
print("PASS native terminal, mixed streams, exact shared offsets, fault prefixes and broken output")
