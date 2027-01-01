# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check a pending HTTP response against events from the actual checked worker."""
import argparse
from contextlib import contextmanager
from hashlib import sha256
from http.client import HTTPConnection, RemoteDisconnected
import json
from pathlib import Path
from queue import Queue, Empty
import runpy
import socket
import subprocess
import tempfile
from threading import Thread
from urllib.parse import urlsplit

HERE = Path(__file__).resolve().parent
HOST = HERE.parent / "HttpDebug/bin/Release/net10.0/GiveHttpDebug.dll"
LESSON = runpy.run_path(str(HERE.parents[1] / "Web/check.py"))["length_lesson"]
TIMEOUT = 10


class Session:
    def __init__(self, process):
        self.process = process
        self.lines = Queue()
        self.address = None

        def capture():
            for line in process.stdout:
                self.lines.put(line)
            self.lines.put(None)

        self.reader = Thread(target=capture, daemon=True)
        self.reader.start()
        self.map = self.get("ready")

    def send(self, text):
        self.process.stdin.write((text + "\n").encode())
        self.process.stdin.flush()

    def get(self, kind=None):
        line = self.lines.get(timeout=TIMEOUT)
        assert line and len(line) <= 4 << 20, (kind, line, self.process.poll())
        obj = json.loads(line)
        assert kind is None or obj["kind"] == kind, (kind, obj)
        return obj

    def listen(self):
        self.send("listen")
        url = self.get("listening")["url"]
        address = urlsplit(url)
        assert url == f"http://127.0.0.1:{address.port}" and address.port
        self.address = address.netloc

    def post(self, value, media="application/json"):
        conn = HTTPConnection(self.address, timeout=TIMEOUT)
        data = value if isinstance(value, bytes) else json.dumps({"input": value}).encode()
        conn.request("POST", "/run", data, {"Content-Type": media})
        return conn

    def held(self, conn):
        # The evaluator has reported the current operation and is waiting.
        # No HTTP response byte and no next operation may already be queued.
        import select
        assert not select.select([conn.sock], [], [], 0)[0]
        try:
            raise AssertionError(self.lines.get(timeout=0.04))
        except Empty:
            pass

    def advance(self, event):
        self.send(f"advance {event['request']} {event['step']}")

    def events(self, expected, inspect):
        start = self.get("begin")
        assert start["request"] == expected and start["step"] == 0
        self.advance(start)
        for i, (op, value) in enumerate(inspect, 1):
            event = self.get("settled")
            assert event["step"] == i and event["request"] == expected
            row = event["row"]
            assert (row["operation"], row["value"]) == (op, value), event
            assert row["function"] == "main" and not row["proven"]
            yield event
            self.advance(event)

    def finish(self, conn, count, request, result, done=None):
        if done is None:
            done = self.get("finish")
        status = 422 if isinstance(result, str) else 200
        assert done == dict(kind="finish", request=request, step=count + 1, status=status)
        self.advance(done)
        assert self.get("end") == dict(kind="end", request=request, status=status)
        body = dict(success=False, failure=result) if status == 422 else dict(success=True, result=result)
        assert reply(conn, status) == body

    def close(self, code=0):
        if not self.process.stdin.closed:
            self.process.stdin.close()
        assert self.process.wait(timeout=TIMEOUT) == code
        self.reader.join(timeout=TIMEOUT)
        assert not self.reader.is_alive()
        if self.address:
            port = int(self.address.split(":")[1])
            with socket.socket() as conn:
                conn.settimeout(1)
                assert conn.connect_ex(("127.0.0.1", port)) != 0


@contextmanager
def session(tool, caller, library):
    with subprocess.Popen(["dotnet", tool, caller, library], stdin=subprocess.PIPE,
                          stdout=subprocess.PIPE, stderr=subprocess.PIPE) as process:
        try:
            host = Session(process)
            yield host
            assert process.poll() is not None
            assert process.stderr.read() == b""
        finally:
            if process.poll() is None:
                process.kill()
                process.wait()


def reply(conn, status):
    try:
        response = conn.getresponse()
        assert response.status == status, response.status
        return json.loads(response.read())
    finally:
        conn.close()


def length(n):
    steps = [("Parameter", str(n)), ("Const", "0"), ("AtLeast", str(n >= 0).lower()),
             ("Flag", str(int(n >= 0))), ("Require", "1" if n >= 0 else "Contract")]
    if n < 0:
        return steps + [("Mul", "Contract")]
    return steps + [("Copy", str(n)), ("Const", "254"),
                    ("Mul", str(n * 254) if n <= 8454660 else "Overflow")]


def independent(tool):
    learn = HERE.parents[2] / "examples/learn"
    labels = learn / "LabelStudio"
    temperature = learn / "Temperature"
    plans = set()
    for caller, library, cases in (
        (labels / "SheetCount.gv", labels / "Sheets.gv",
         ((322122541, 26843546), (-1, "Contract"), (13, 2))),
        (labels / "Serial/SheetCount.gv", labels / "Sheets.gv",
         ((322122541, "Overflow"), (-1, "Contract"), (13, 2))),
        (labels / "PrintCost.gv", labels / "Sheets.gv",
         ((322122541, "Overflow"), (-1, "Contract"), (13, 160))),
        (temperature / "Reading.gv", temperature / "ThermalUnits.gv",
         ((-179, -2), (1193046294, "Overflow"), (0, 320)))):
        with session(tool, caller, library) as s:
            plans.add(s.map["planSha256"])
            print("Direct", caller.parent.name, caller.name, s.map["planSha256"][:10])
            s.listen()
            for request, (n, expected) in enumerate(cases, 1):
                conn = s.post(n)
                offer = s.get("begin")
                assert offer["step"] == 0 and offer["request"] == request
                s.advance(offer)
                rows = {}
                while True:
                    event = s.get()
                    if event["kind"] == "finish":
                        break
                    assert event["kind"] == "settled" and event["step"] == len(rows) + 1
                    assert event["request"] == request and not event["row"]["proven"]
                    row = event["row"]
                    slot = row["slot"]
                    op = s.map["operations"][slot-1]
                    assert row["operation"] == op["operation"] and slot not in rows
                    rows[slot] = row
                    s.advance(event)
                if library.parent == labels:
                    # Serial demands the count first. A failed precondition
                    # there stops before the price, even in a serial caller.
                    assert (22 in rows) == (caller.stem == "PrintCost" or
                                            caller.parent.name == "Serial" and n >= 0)
                    if n == 322122541 and expected == "Overflow":
                        assert rows[22]["phase"] == "fault" and rows[22]["operation"] == "Mul"
                if caller.parent.name == "Serial":
                    assert s.map["resultSlot"] == 23 and rows[23]["operation"] == "Copy"
                s.finish(conn, len(rows), request, expected, event)
            s.close()
    assert len(plans) == 4
    print("PASS selected cost, projected count, serial requirement and signed temperatures")


def main(tool, scratch):
    helper, app, _ = LESSON()
    library, caller = (scratch / part / "Main.gv" for part in ("Library 📐", "Caller"))
    project = json.dumps(dict(schema="give.project.v3", source="Main.gv"))
    for file, text in [(library, helper), (caller, app)]:
        file.parent.mkdir()
        file.write_text(text)
    Path(str(caller) + ".json").write_text(project)

    # Same basename in two different directories. An invalid selection
    # cannot reach ready, even if the private input pipe already says listen.
    bad_entry = app.replace("main(int", "main(bool").replace("Inches(n)", "Inches(1)")
    for source, consumer, place in (
        (helper, app.replace("Inches(n)", "Millimetres(n)"), f"Caller {caller}(6,21): error MS3058"),
        (helper, app.replace("import Length;", "import Wrong;"), f"Caller {caller}(2,8): error GV4001"),
        (helper.replace("254;", ";"), app, f"Library {library}(6,35): error MS2004"),
        (helper, bad_entry, f"Caller {caller}(4,12): error MS5299")):
        library.write_text(source)
        caller.write_text(consumer)
        failed = subprocess.run(["dotnet", tool, caller, library], input=b"listen\n",
                                capture_output=True, timeout=TIMEOUT)
        assert failed.returncode == 1 and not failed.stdout and failed.stderr.decode().startswith(place), failed
    print("PASS original caller and helper paths, first error and no ready on invalid source")
    library.write_text(helper)
    caller.write_text(app)
    with session(tool, caller, library) as s:
        m = s.map
        assert m["entry"] == "Bench.main" and m["resultSlot"] == 8
        assert m["planSha256"] == "78343e1ff5fbaa4db484c932a4bd0f2e3ad068ac478d30627cd4d89a3a5d1bf4"
        assert m["libraryManifestSha256"] is None
        assert m["sources"] == [sha256(f.read_bytes()).hexdigest() for f in (caller, library)]
        mul = m["operations"][7]
        assert mul["inputs"] == [6, 7] and [(p["document"], p["line"]) for p in mul["path"]] == [(0, 6), (1, 11)]
        s.listen()
        for payload, status in ((b'{"input":0,"input":1}', 400), (1.5, 400), (2147483648, 400),
                                (b'{"other":0}', 400), (b'{"input":1,"extra":0}', 400)):
            reply(s.post(payload), status)
        reply(s.post(1, "text/plain"), 415)
        # One POST, no second evaluation on any step or on Continue.
        for request, (n, expected) in enumerate(((12, 3048), (8454661, "Overflow"),
                                                (-1, "Contract"), (8454660, 2147483640), (12, 3048)), 1):
            conn = s.post(n)
            for event in s.events(request, length(n)):
                row = event["row"]
                if event["step"] == 6 and request == 1:
                    assert row["operation"] == "Copy" and row["value"] == "12"
                    reply(s.post(2), 409)
                    health = HTTPConnection(s.address, timeout=TIMEOUT)
                    health.request("GET", "/health")
                    assert reply(health, 200) == {"status": "ok"}
                    s.send("advance 1 5")
                    s.held(conn)
                if event["step"] in (7, 8) and request in (1, 2):
                    s.held(conn)
                if row["phase"] == "fault":
                    assert event["origin"] == (5 if n < 0 else 8)
            s.finish(conn, len(length(n)), request, expected)

        # Disconnect withdraws only the pending request. Even a reply with
        # the correct event number from that request cannot release its peer.
        conn = s.post(12)
        events = s.events(6, length(12))
        old = next(events)
        conn.close()
        assert s.get("aborted") == dict(kind="aborted", request=6, admitted=True)
        conn = s.post(12)
        for event in s.events(7, length(12)):
            if event["step"] == 1:
                s.advance(old)
                s.held(conn)
        s.finish(conn, 8, 7, 3048)
        conn = s.post(12)
        next(s.events(8, length(12)))
        s.close()
        interrupted(conn)
    print("PASS pending POST through Copy, Const, Mul, health, busy, error origin, client loss, reuse and owner EOF")

    Path(str(library) + ".json").write_text(project)
    with session(tool, caller, library) as s:
        assert s.map["libraryManifestSha256"] == sha256(project.encode()).hexdigest()
        s.close()  # No permission to listen.
    for command, code in (("stop", 0), ("bad", 1)):
        with session(tool, caller, library) as s:
            s.listen()
            conn = s.post(12)
            next(s.events(1, length(12)))
            s.send(command)
            s.close(code)
            interrupted(conn)

    caller.write_text(app.replace("ToTenths(Inches(n))", "Recover(ToTenths(Inches(n)), 42)"))
    with session(tool, caller, library) as s:
        s.listen()
        conn = s.post(8454661)
        for event in s.events(1, length(8454661) + [("Const", "42"), ("Recover", "42")]):
            if event["row"]["operation"] == "Recover":
                assert event["row"]["caught"] == "Overflow"
        s.finish(conn, 10, 1, 42)
        s.close()
    print("PASS no implicit listen, Stop, invalid owner message and genuine recovery to HTTP 200")


def interrupted(conn):
    try:
        assert conn.getresponse().status == 503
    except (RemoteDisconnected, ConnectionResetError):
        pass
    finally:
        conn.close()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, default=HOST)
    with tempfile.TemporaryDirectory(prefix="Give request ") as folder:
        tool = parser.parse_args().host.resolve(strict=True)
        main(tool, Path(folder).resolve())
        independent(tool)
