# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Task lifecycle and request controls. The desktop suite covers actual Run Task."""
from contextlib import contextmanager
import errno
import json
import os
from pathlib import Path
import re
import runpy
from select import select
import shutil
import signal
import socket
import subprocess
import sys
import time

HERE = Path(__file__).resolve().parent
TASK = HERE / "run_task.py"


def require(condition, message):
    if not condition:
        raise AssertionError(message)


def take(p, marker, timeout=12):
    seen = b""
    deadline = time.monotonic() + timeout
    while marker not in seen and len(seen) < 32768:
        if not select([p.stdout], [], [], max(0, deadline - time.monotonic()))[0]:
            break
        data = os.read(p.stdout.fileno(), 4096)
        if not data:
            break
        seen += data
    require(marker in seen, (marker, seen))
    return seen


@contextmanager
def process(args, **options):
    with subprocess.Popen(args, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          bufsize=0, **options) as child:
        try:
            yield child
        finally:
            if child.poll() is None:
                child.terminate()
                try:
                    child.wait(timeout=7)
                except subprocess.TimeoutExpired:
                    child.kill()


def stopped(port):
    # Do not send a request to anything that might have reused a port.
    deadline = time.monotonic() + 5
    while True:
        with socket.socket() as probe:
            probe.settimeout(1)
            if probe.connect_ex(("127.0.0.1", port)) == errno.ECONNREFUSED:
                return
        require(time.monotonic() < deadline, f"Listener on {port} did not close")
        time.sleep(0.05)


def host_lifetime(image):
    program = ["dotnet", image / "GiveHttp.dll"]
    for data in (b"", b"X"):
        out = subprocess.run([*program, "--task"], input=data, capture_output=True, timeout=10)
        require(out.returncode != 0 and out.stdout.strip() == b"Ready to bind", out)
    with socket.socket() as other:
        other.bind(("127.0.0.1", 0))
        other.listen()
        port = other.getsockname()[1]
        out = subprocess.run([*program, "--port", str(port)], input=b"", capture_output=True, timeout=10)
        require(out.returncode != 0 and not out.stdout and out.stderr, out)
        with socket.create_connection(other.getsockname(), timeout=2):
            other.settimeout(2)
            other.accept()[0].close()


def saved_files(root, image):
    # Use a barrier in place of publishing so we can cancel at a known
    # point or swap a sibling before handoff. Reuse the real deployed host.
    source = root / "Experiments/Web"
    source.mkdir(parents=True)
    shutil.copy2(TASK, source)
    lesson = root / "print studio"
    lesson.mkdir()
    for name in ("Sheets.gv", "PrintCost.gv", "PrintCost.gv.json"):
        shutil.copyfile(HERE.parents[1] / "examples/learn/LabelStudio" / name, lesson / name)
    publisher = root / "give"
    publisher.write_text("""#!/usr/bin/env python3
import os, pathlib, shutil, signal, sys
lib, caller, out = map(pathlib.Path, sys.argv[3:])
assert sys.argv[1:3] == ['publish-http', '--source']
assert lib.name == 'Sheets.gv' and caller.name == 'PrintCost.gv'
assert lib.read_bytes() == (pathlib.Path('print studio') / lib.name).read_bytes()
assert not lib.with_suffix('.gv.json').exists()
assert caller.with_suffix('.gv.json').is_file()
if os.environ['MODE'] == 'hold':
    print('publish barrier', os.getpid(), file=sys.stderr, flush=True)
    signal.pause()
    sys.exit(1)
shutil.copytree(os.environ['TEST_IMAGE'], out)
""")
    publisher.chmod(0o700)
    args = [sys.executable, "-IBu", source / TASK.name, lesson / "PrintCost.gv"]
    for mode in ("stop", "new-sibling", "replacement", "eof", "kill"):
        tmp = root / mode
        tmp.mkdir()
        env = dict(os.environ, TMPDIR=str(tmp), TEST_IMAGE=str(image),
                   MODE="hold" if mode in ("stop", "new-sibling", "replacement") else "start")
        with process(args, env=env) as p:
            take(p, b"[Sheets.gv]")
            p.stdin.write(b"\n")
            sibling = lesson / "Sheets.gv.json"
            if env["MODE"] == "hold":
                barrier = take(p, b"publish barrier")
                pid = int(barrier.split(b"publish barrier ")[-1].strip())
                if mode == "stop":
                    p.send_signal(signal.SIGINT)
                elif mode == "new-sibling":
                    sibling.write_text('{"schema":"give.project.v3","source":"Sheets.gv"}')
                else:
                    file = lesson / "PrintCost.gv"
                    duplicate = lesson / "same.gv"
                    shutil.copy2(file, duplicate)
                    duplicate.replace(file)
                expected = b"task stopped" if mode == "stop" else b"Saved files changed"
                message = take(p, expected)
                require(p.wait(timeout=10) == (0 if mode == "stop" else 1) and
                        b"Listening on" not in message + p.stdout.read(), mode)
                sibling.unlink(missing_ok=True)
                try:
                    os.kill(pid, 0)
                except ProcessLookupError:
                    require(not list(tmp.glob("give-local-http-*")), mode)
                    continue
                raise AssertionError("Publisher survived a canceled build")
            ready = take(p, b"Ctrl+C stops")
            port = int(re.search(rb"Listening on http://127\.0\.0\.1:(\d+)", ready)[1])
            if mode == "kill":
                p.kill()
            else:
                p.stdin.close()
            require(p.wait(timeout=10) == (-signal.SIGKILL if mode == "kill" else 0), mode)
            stopped(port)
        if mode != "kill":
            require(not list(tmp.glob("give-local-http-*")), mode)


def client_controls():
    # Observe the real task client against a counting loopback peer. A
    # socket close must never cause another connection, even at the same URL.
    for case in ("disconnect", "redirect", "held", "idle"):
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            listener.listen()
            listener.settimeout(6)
            port = listener.getsockname()[1]
            with process([sys.executable, "-IBu", __file__, "--peer", str(port)]) as p:
                peer, _ = listener.accept()
                with peer, peer.makefile("rb") as stream:
                    peer.settimeout(5)
                    take(p, b"Ctrl+C stops")
                    p.stdin.write(b"\n-2147483649\n2147483648\n0xA\n12.5\n+1")
                    take(p, b"No request sent.")
                    require(not select([peer], [], [], 0.1)[0], "Sent an invalid or partial line")
                    p.stdin.write(b"3\n")
                    require(stream.readline() == b"POST /run HTTP/1.1\r\n", "Expected a single POST")
                    headers = {}
                    while (header := stream.readline()) != b"\r\n":
                        key, value = header.split(b":", 1)
                        headers[key.lower()] = value.strip()
                    require(json.loads(stream.read(int(headers[b"content-length"]))) == {"input": 13}, case)
                    if case == "held":
                        p.terminate()
                        require(p.wait(timeout=5) == 0, "Held request did not stop")
                    elif case == "redirect":
                        peer.sendall(b"HTTP/1.1 307 Temporary Redirect\r\nContent-Length: 0\r\n"
                                     b"Location: /again\r\n\r\n")
                        take(p, b"Unexpected HTTP 307")
                        require(p.wait(timeout=5) == 1, "Redirect was followed")
                    elif case == "idle":
                        body = b'{"success":true,"result":160}'
                        peer.sendall(b"HTTP/1.1 200 OK\r\nContent-Length: %d\r\n\r\n" % len(body) + body)
                        take(p, b"HTTP 200")
                        peer.shutdown(socket.SHUT_WR)
                        take(p, b"Typed requests are off.")
                        p.stdin.write(b"14\n")
                        require(b"Typed requests are off." not in take(p, b"No request sent."), "Idle loop")
                        p.stdin.close()
                        require(p.wait(timeout=5) == 0, "Task stdin EOF failed to stop")
                    else:
                        peer.shutdown(socket.SHUT_WR)
                        take(p, b"connection closed")
                        require(p.wait(timeout=5) == 1, "Lost peer not reported")
                    require(not stream.read(1), "Sent an extra request")
                require(not select([listener], [], [], 0)[0], "Opened a replacement connection")


def pending_stop():
    # Queue the handler without interrupting the underlying system call.
    # The peer deliberately sends no bytes and stays connected until exit.
    from _thread import interrupt_main
    from http.client import HTTPConnection
    from threading import Timer

    task = runpy.run_path(str(TASK))
    terminal = task["Terminal"]()
    terminal.serving = True
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        listener.listen()
        client = HTTPConnection(*listener.getsockname(), timeout=10)
        client.connect()
        peer, _ = listener.accept()
        with peer:
            previous = signal.signal(signal.SIGTERM, terminal.stop)
            timer = Timer(0.15, interrupt_main, args=(signal.SIGTERM,))
            try:
                start = time.monotonic()
                timer.start()
                task["post"](client, 13)
                raise AssertionError("Unexpected response from a held peer")
            except task["Stopped"]:
                require(time.monotonic() - start < 5, "Pending stop waited for HTTP timeout")
            finally:
                timer.cancel()
                timer.join()
                signal.signal(signal.SIGTERM, previous)
                client.close()


def check(work, image):
    host_lifetime(image)
    saved_files(work / "isolated task", image)
    client_controls()
    pending_stop()
    print("PASS task snapshot, canceled publish, port conflict, task death, EOF, input framing, held stop and no reconnect")


if __name__ == "__main__":
    from types import SimpleNamespace

    if sys.argv[1:2] != ["--peer"]:
        sys.exit("Run the task controls through Experiments/Web/check.py.")
    task = runpy.run_path(str(TASK))
    terminal = task["Terminal"]()
    signal.signal(signal.SIGTERM, terminal.stop)
    child = SimpleNamespace(poll=lambda: None, stdin=SimpleNamespace(closed=False))
    snapshot = SimpleNamespace(current=lambda: True, check=lambda **_: None)
    try:
        terminal.serving = True
        task["interact"](terminal, child, snapshot, "test", int(sys.argv[2]))
    except task["Stopped"]:
        pass
    except ValueError as error:
        sys.exit(str(error))
