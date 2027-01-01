# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise compiled MonadSharp programs over real, ephemeral Kestrel listeners."""

import http.client
import json
import os
import re
import signal
import subprocess
import tempfile
import threading
import time
import unittest
from collections import deque
from concurrent.futures import ThreadPoolExecutor
from contextlib import closing, contextmanager
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
TIMEOUT = 20


class WebChecks(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        scratch = ROOT / "tmp"
        scratch.mkdir(exist_ok=True)
        work = tempfile.TemporaryDirectory(dir=scratch)
        cls.addClassCleanup(work.cleanup)
        out = Path(work.name) / "host"
        subprocess.run(
            ["dotnet", "build", "Experiments/Web", "-c", "Release", "--nologo",
             "--artifacts-path", Path(work.name) / "build", "-o", out],
            cwd=ROOT, check=True, timeout=180,
        )
        cls.dll = out / "Monad.Web.dll"

    @contextmanager
    def server(self, name):
        # Run the host directly so SIGINT targets Kestrel, not a build wrapper.
        env = {k: v for k, v in os.environ.items() if not k.upper().startswith(
            ("ASPNETCORE_", "DOTNET_URLS", "DOTNET_KESTREL__", "KESTREL__"))}
        command = ["dotnet", self.dll, "serve", f"examples/apps/{name}.msf", "--port", "0"]
        log = deque(maxlen=20)
        ready = threading.Event()
        port = None
        with subprocess.Popen(command, cwd=ROOT, env=env, start_new_session=True,
                              stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True) as host:
            def collect():
                nonlocal port
                for line in host.stdout:
                    log.append(line)
                    match = re.fullmatch(r"Listening on http://127\.0\.0\.1:([0-9]+)", line.strip())
                    if match:
                        port = int(match[1])
                        ready.set()
                ready.set()  # Surface early startup failures without waiting for timeout.

            reader = threading.Thread(target=collect, daemon=True)
            reader.start()
            try:
                ready.wait(TIMEOUT)
                self.assertTrue(port and 0 < port <= 65535, f"{name} did not start: {''.join(log)}")
                self.health(port)
                yield port, host
                self.assertEqual(host.wait(timeout=TIMEOUT), 0, f"shutdown failed: {''.join(log)}")
            finally:
                if host.poll() is None:
                    host.kill()
                    host.wait(timeout=TIMEOUT)
                reader.join(timeout=TIMEOUT)

    def request(self, port, body=None, status=200, media="application/json"):
        # Fresh connections, no proxy settings, and no redirects off loopback.
        with closing(http.client.HTTPConnection("127.0.0.1", port, timeout=TIMEOUT)) as conn:
            if body is None:
                conn.request("GET", "/health")
            else:
                data = body if isinstance(body, bytes) else json.dumps(body).encode()
                conn.request("POST", "/run", data, {"Content-Type": media})
            response = conn.getresponse()
            raw = response.read()
            self.assertEqual(response.status, status, f"{body!r}"[:120] + f" -> {raw[:400]!r}")
            if status in (200, 422):
                self.assertEqual(response.headers.get_content_type(), "application/json")
                return json.loads(raw)
            self.assertEqual(response.headers.get_content_type(), "application/problem+json")
            problem = json.loads(raw)
            self.assertEqual(problem["status"], status)
            self.assertTrue(problem["detail"])
            self.assertNotIn("events", problem)

    def health(self, port):
        self.assertEqual(self.request(port), {"status": "ok"})

    def report(self, port, inputs, output, result, canceled=False):
        report = self.request(port, inputs, 422 if result is None else 200)
        return self.check_report(report, inputs, output, result, canceled)

    def check_report(self, report, inputs, output, result, canceled=False):
        self.assertIs(report["success"], result is not None)
        self.assertEqual(report["result"], result)
        events = report["events"]
        self.assertEqual(events[-1]["kind"], "drain")

        def select(kind):
            return [e for e in events if e["kind"] == kind]

        self.assertEqual([e["value"] for e in select("drain")], [result])
        expected = [] if result is None else [result]
        self.assertEqual([e["value"] for e in select("publish")], expected)
        self.assertEqual([e["error"] for e in select("failed")],
                         ["division by zero"] if result is None else [])
        starts = [e["resource"] for e in select("start") if e.get("resource")]
        self.assertCountEqual(starts, list(inputs) + ([output] if result is not None else []))
        resources = [(e["resource"], e["value"]) for e in select("ok") if e.get("resource")]
        observed = [(k, v) for k, v in inputs.items() if not (canceled and k == "remote")]
        self.assertCountEqual(resources, observed + [(output, v) for v in expected])
        for kind in ("cancel-request", "canceled"):
            self.assertEqual([e["resource"] for e in select(kind)], ["remote"] if canceled else [])
        return events[-1]["ms"]

    def batch(self, port, output, cases):
        barrier = threading.Barrier(len(cases), timeout=TIMEOUT)

        def execute(case):
            inputs, expected, canceled = case
            barrier.wait()
            try:
                return self.report(port, inputs, output, expected, canceled)
            except AssertionError as error:
                raise AssertionError(f"request {inputs}: {error}") from error

        with ThreadPoolExecutor(max_workers=len(cases)) as pool:
            start = time.monotonic()
            durations = list(pool.map(execute, cases))
            return sum(durations), (time.monotonic() - start) * 1000

    def test_calculator(self):
        with self.server("calculator") as (port, host):
            valid = {"left": 6, "op": 3, "right": 7}
            for bad in (
                b"{", b"null", [], {"left": 1, "op": 1}, dict(valid, extra=1),
                b'{"left":6,"op":3,"right":7,"left":4}', dict(valid, left=True),
                dict(valid, left="6"), dict(valid, right=2147483648), dict(valid, op=6),
            ):
                with self.subTest(body=bad):
                    self.request(port, bad, 400)
            self.request(port, valid, 415, "text/plain")
            boundary = json.dumps(valid).encode().ljust(65536)
            self.check_report(self.request(port, boundary), valid, "answer", 42)
            self.request(port, boundary + b" ", 413)
            self.batch(port, "answer", [
                ({"left": left, "op": op, "right": right}, result, False)
                for left, op, right, result in [
                    (2147483647, 1, 1, -2147483648), (2, 2, 7, -5), (6, 3, 7, 42),
                    (-17, 4, 5, -3), (-17, 5, 5, -2), (8, 4, 0, None), (9, 5, 0, None),
                ]
            ])
            self.report(port, {"left": 19, "op": 1, "right": 0}, "answer", 19)
            self.health(port)
            host.send_signal(signal.SIGINT)

    def test_overlapping_quotes(self):
        with self.server("quote") as (port, host):
            total, elapsed = self.batch(port, "total", [
                ({"number": units, "remote": rate}, price, cancel)
                for units, rate, price, cancel in [
                    (4, 900, 48, True), (10, 8, 90, False), (7, 700, 84, True),
                    (11, 14, 165, False), (12, 5, 72, False), (13, 3, 52, False),
                ]
            ])
            # Serial execution cannot accumulate more server time than the
            # enclosing client interval. No particular throughput is assumed.
            self.assertGreater(total, elapsed, f"no observed overlap: {total:.0f} vs {elapsed:.0f} ms")
            print(f"Six quotes used {total:.0f} ms of combined runtime in {elapsed:.0f} ms of client time.")
            self.health(port)
            self.stop_during_quote(port, host)

    def stop_during_quote(self, port, host):
        # A 100 Continue response proves Kestrel is reading this request.
        # Signal shutdown before supplying the body, without racing a sleep.
        inputs = {"number": 14, "remote": 3}
        body = json.dumps(inputs).encode()
        with closing(http.client.HTTPConnection("127.0.0.1", port, timeout=TIMEOUT)) as conn:
            conn.putrequest("POST", "/run")
            conn.putheader("Expect", "100-continue")
            conn.putheader("Content-Type", "application/json")
            conn.putheader("Content-Length", str(len(body)))
            conn.endheaders()
            with conn.sock.makefile("rb") as interim:
                self.assertEqual(interim.readline(), b"HTTP/1.1 100 Continue\r\n")
                self.assertEqual(interim.readline(), b"\r\n")
            host.send_signal(signal.SIGINT)
            conn.send(body)
            response = conn.getresponse()
            self.assertEqual(response.status, 200)
            self.check_report(json.load(response), inputs, "total", 56)


if __name__ == "__main__":
    unittest.main(verbosity=2)
