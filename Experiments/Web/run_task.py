# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""VS Code process task for a saved Give caller and its library (POSIX)."""
from contextlib import contextmanager
from hashlib import sha256
from http.client import HTTPConnection, HTTPException
import json
import os
from pathlib import Path
import re
from select import select
import signal
import socket
import stat
import subprocess
import sys
from tempfile import TemporaryDirectory
import time

ROOT = Path(__file__).resolve().parents[2]
PROMPT = "Type an integer and press Enter to POST /run. Ctrl+C stops this server."
CHANGED = "Saved files changed during publication. Save All and run the task again."
LOST = "The local HTTP connection closed. Run the task again to reconnect."


class IdleClose(Exception):
    pass


class Stopped(Exception):
    pass


class Terminal:
    """Keep the task's input separate from the server's private lifetime pipe."""

    def __init__(self):
        self.pending = b""
        self.stopping = self.serving = False

    def stop(self, *_):
        if not self.stopping:
            self.stopping = True
            # Unwind even a stalled request immediately. During startup
            # use checkpoints so we always own the child before unwinding.
            if self.serving:
                raise Stopped

    def check(self):
        if self.stopping:
            raise Stopped

    def line(self, wait, connection=None):
        self.check()
        # Check the one client socket even when stdin already has a
        # complete line. Never turn a closed socket into a new connection.
        read = [0] if connection is None else [0, connection]
        buffered = b"\n" in self.pending
        ready, _, _ = select(read, [], [], 0 if buffered else wait)
        self.check()
        if 0 in ready and not buffered:
            data = os.read(0, 4096)
            if not data:
                raise Stopped
            self.pending += data
        if connection is not None and connection in ready:
            if connection.recv(1, socket.MSG_PEEK):
                raise ValueError("Unexpected data between HTTP requests.")
            raise IdleClose
        if b"\n" not in self.pending:
            if len(self.pending) > 4096:
                raise ValueError("Input line too long.")
            return None
        raw, self.pending = self.pending.split(b"\n", 1)
        return os.fsdecode(raw.rstrip(b"\r"))

    def publishing(self):
        if self.line(0) is not None:
            print("Wait for the listening address before entering a number.")


def label(path):
    text = os.fsdecode(path)
    return text if text.isprintable() else repr(text)


def source(path):
    path = Path(os.path.abspath(path))
    if (path.suffix != ".gv" or not path.is_relative_to(ROOT) or
            path.resolve() != path or not path.is_file()):
        raise ValueError(f"Choose a saved .gv file in this checkout: {path}")
    return path


def stamp(path):
    try:
        item = path.lstat()
    except FileNotFoundError:
        return None
    if not stat.S_ISREG(item.st_mode):
        raise ValueError(f"Expected a regular file: {path}")
    return item.st_dev, item.st_ino, item.st_size, item.st_mtime_ns, item.st_ctime_ns


class Snapshot:
    def __init__(self, work, caller, library):
        self.files = {}
        self.content = {}
        self.caller = self.copy(work / "caller", caller, True)
        self.library = self.copy(work / "library", library, False)
        self.labels = [(b"Caller ", self.caller, caller), (b"Library ", self.library, library)]
        self.check()

    def copy(self, folder, src, required):
        folder.mkdir()
        for p in (src, src.with_suffix(".gv.json")):
            state = self.files[p] = stamp(p)
            if state is None:
                if not required and p != src:
                    continue
                if p != src:
                    raise ValueError(f"Missing caller project {label(p)}. Open {label(src.name)} and run "
                                     "Give: Create or Save as Give Project.")
                raise ValueError(f"Missing saved file: {p}")
            limit = 1 << 20 if p == src else 16384
            with p.open("rb") as stream:
                data = stream.read(limit + 1)
            if len(data) > limit:
                raise ValueError(f"File too large: {p}")
            self.content[p] = data
            (folder / p.name).write_bytes(data)
        return folder / src.name

    def diagnostic(self, line):
        # Map only the selected role and exact staging path at the start of
        # a diagnostic. Keep compiler excerpts and unrelated output intact.
        prefix = b"MS5299 " if line.startswith(b"MS5299 ") else b""
        for role, staged, original in self.labels:
            head = prefix + role + os.fsencode(staged)
            if not line.startswith(head):
                continue
            rest = line[len(head):]
            where = re.match(rb"\(([1-9][0-9]*),([1-9][0-9]*)\): error ", rest)
            if where:
                self.check(contents=True)
                return (b"Give HTTP " + role + os.fsencode(label(original)) + b":" + where[1] + b":" +
                        where[2] + b": error " + rest[where.end():])
            if rest.startswith((b".json: ", b": ")):
                self.check(contents=True)
                return prefix + role + os.fsencode(label(original)) + rest
        # Keep an excerpt, caret or build log visibly separate from the
        # verified file and position, even when its text looks like a header.
        return b"| " + line

    def current(self):
        try:
            return all(stamp(p) == initial for p, initial in self.files.items())
        except (OSError, ValueError):
            return False

    def check(self, *, contents=False):
        if not self.current():
            raise ValueError(CHANGED)
        if contents:
            for path, data in self.content.items():
                with path.open("rb") as stream:
                    if stream.read(len(data) + 1) != data:
                        raise ValueError(CHANGED)
            if not self.current():
                raise ValueError(CHANGED)


@contextmanager
def owned(args, work, *, host=False, output=None):
    # No shell, shared terminal input, PID file or lookup by port. Give
    # publishing its own process group so cancellation includes its build.
    env = dict(os.environ, TMPDIR=str(work), TEMP=str(work), TMP=str(work),
               MSBUILDDISABLENODEREUSE="1", DOTNET_PROCESSOR_COUNT="1")
    child = subprocess.Popen(args, cwd=ROOT, start_new_session=True, env=env,
                             stdin=subprocess.PIPE if host else subprocess.DEVNULL,
                             stdout=subprocess.PIPE if host else output,
                             stderr=None if host else subprocess.PIPE)
    try:
        yield child
    finally:
        if child.stdin is not None:
            try:
                child.stdin.close()
            except BrokenPipeError:
                pass
        if not host and child.poll() is None:
            try:
                os.killpg(child.pid, signal.SIGTERM)
            except ProcessLookupError:
                pass
        try:
            child.wait(timeout=5)
        except subprocess.TimeoutExpired:
            if host:
                child.kill()
            else:
                os.killpg(child.pid, signal.SIGKILL)
            child.wait()
        if child.stdout is not None:
            child.stdout.close()
        if child.stderr is not None:
            child.stderr.close()


def publish(work, snapshot, terminal):
    target = work / "app"
    args = [ROOT / "give", "publish-http", "--source", snapshot.library, snapshot.caller, target]
    print("Publishing saved files…")
    with owned(args, work, output=subprocess.DEVNULL) as child:
        # Drain compiler diagnostics during publication. readline() on a
        # partial line could otherwise prevent cancellation and stale checks.
        pending = b""
        while True:
            terminal.publishing()
            snapshot.check()
            done = child.poll() is not None
            if select([child.stderr], [], [], 0 if done else 0.25)[0]:
                chunk = os.read(child.stderr.fileno(), 16384)
                if chunk:
                    *lines, pending = (pending + chunk).split(b"\n")
                    for line in lines:
                        sys.stderr.buffer.write(snapshot.diagnostic(line) + b"\n")
                    if len(pending) >= 32768:
                        sys.stderr.buffer.write(b"| " + pending)
                        pending = b""
                    sys.stderr.buffer.flush()
                    continue
            if done:
                break
            try:
                child.wait(timeout=0.1)
            except subprocess.TimeoutExpired:
                pass
        terminal.check()
        snapshot.check()
        if pending:
            sys.stderr.buffer.write(snapshot.diagnostic(pending) + b"\n")
        if child.returncode:
            raise ValueError("Publication failed. Fix the error above, save and rerun the task.")
    snapshot.check()
    metadata = json.loads((target / "api.json").read_bytes())
    if sha256((target / "GiveNumeric.dll").read_bytes()).hexdigest() != metadata["assemblySha256"]:
        raise ValueError("Published calculation does not match its manifest.")
    return target, metadata["planSha256"]


def handshake(child, snapshot, terminal):
    deadline = time.monotonic() + 30
    buf = b""
    while time.monotonic() < deadline and len(buf) < 4096:
        terminal.publishing()
        snapshot.check()
        if select([child.stdout], [], [], 0.2)[0]:
            data = os.read(child.stdout.fileno(), 4096)
            if not data:
                break
            buf += data
            if buf.endswith(b"\n"):
                return buf.rstrip(b"\r\n")
    raise ValueError("The local server failed to start.")


def post(client, number):
    # HTTPConnection normally opens a new socket after a close. This task
    # must never silently follow a different process at the same address.
    client.request("POST", "/run", body=json.dumps({"input": number}),
                   headers={"Content-Type": "application/json"})
    # A stop can already be pending when the socket starts waiting for
    # the first response byte. Give the signal handler a chance to run
    # even if no system call was interrupted. Keep the original deadline.
    deadline = time.monotonic() + client.timeout
    while True:
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            raise TimeoutError("Timed out waiting for the local HTTP response.")
        if select([client.sock], [], [], min(0.25, remaining))[0]:
            break
    with client.getresponse() as response:
        body = response.read(4097)
        if response.status not in (200, 422) or len(body) > 4096:
            raise ValueError(f"Unexpected HTTP {response.status} response. No retry.")
        print(f"HTTP {response.status} {body.decode('utf-8')}")


def interact(terminal, child, snapshot, plan, port):
    client = HTTPConnection("127.0.0.1", port, timeout=10)
    client.auto_open = False
    try:
        client.connect()
        if child.poll() is not None:
            raise ConnectionError(LOST)
        snapshot.check(contents=True)
        url = f"http://127.0.0.1:{port}"
        print(f"Listening on {url}")
        print(f"Serving plan {plan}")
        print(f"""curl -sS -H 'Content-Type: application/json' -d '{{"input":13}}' {url}/run""")
        print(PROMPT)
        changed = False
        while True:
            terminal.check()
            if child.poll() is not None or child.stdin.closed:
                raise ValueError("The local server stopped. Run the task again.")
            try:
                line = terminal.line(0.25, client.sock)
            except IdleClose:
                # An idle keep-alive timeout ends only the typed client.
                # The task's private lifetime pipe still owns the server.
                client.close()
                if child.poll() is not None or child.stdin.closed:
                    raise ValueError("The local server stopped. Run the task again.")
                print(f"Typed requests are off. The server is still running at {url} for curl. "
                      "Press Ctrl+C and rerun the task to type requests again.")
                continue
            if not changed and not snapshot.current():
                changed = True
                print("Saved files changed. Still serving the previous build. Stop and rerun to publish changes.")
            if line is None:
                continue
            if client.sock is None:
                print("No request sent. Use curl or restart the task.")
                continue
            text = line.strip(" \t")
            if (not re.fullmatch(r"[+-]?[0-9]{1,64}", text) or
                    not -(1 << 31) <= (number := int(text)) < (1 << 31)):
                print("Enter a signed 32-bit integer. No request sent.")
                continue
            terminal.check()
            post(client, number)
            if client.sock is None:
                raise ConnectionError(LOST)
    except (HTTPException, OSError) as error:
        raise ValueError(LOST) from error
    finally:
        client.close()


def run(caller):
    terminal = Terminal()
    for signum in (signal.SIGINT, signal.SIGTERM, signal.SIGHUP):
        signal.signal(signum, terminal.stop)
    print("Save All first. This task runs files on disk.")
    caller = source(caller)
    print("Caller:", label(caller))
    print("Library path relative to the caller [Sheets.gv]: ", end="", flush=True)
    name = None
    while name is None:
        name = terminal.line(0.25)
    library = source(caller.parent / (name or "Sheets.gv"))
    if library.samefile(caller):
        raise ValueError("Choose a separate library for this caller.")
    print("Library:", label(library))
    with TemporaryDirectory(prefix="give-local-http-") as folder:
        work = Path(folder)
        snapshot = Snapshot(work, caller, library)
        target, plan = publish(work, snapshot, terminal)
        with owned(["dotnet", target / "GiveHttp.dll", "--task"], work, host=True) as child:
            if handshake(child, snapshot, terminal) != b"Ready to bind":
                raise ValueError("Unexpected local HTTP host.")
            snapshot.check(contents=True)
            terminal.check()
            child.stdin.write(b"G")
            child.stdin.flush()
            notice = handshake(child, snapshot, terminal)
            match = re.fullmatch(rb"Listening on http://127\.0\.0\.1:([1-9][0-9]{0,4})", notice)
            if not match or int(match[1]) > 65535:
                raise ValueError("Expected a loopback listening address.")
            try:
                terminal.serving = True
                terminal.check()
                interact(terminal, child, snapshot, plan, int(match[1]))
            finally:
                terminal.serving = False


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit("Open a saved Give caller and run the local HTTP task.")
    try:
        run(Path(sys.argv[1]))
    except Stopped:
        print("Local HTTP task stopped.")
    except (OSError, ValueError) as exc:
        sys.exit(f"Cannot continue the local HTTP task: {exc}")
