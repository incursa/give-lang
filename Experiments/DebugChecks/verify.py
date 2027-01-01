# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise the real Apps debug process over stdin/stdout. No debugger internals are imported."""

import argparse
import json
import tempfile
import unittest
from pathlib import Path

from session import check_program, check_trace, launch, site_text

ROOT = Path(__file__).resolve().parents[2]
DEFAULT_DLL = ROOT / "Experiments/Apps/bin/Release/net10.0/Apps.dll"

NESTED = """int main() {
    /* 🧮 */ var count = read(input.number);
    var first = Twice(count);
    var second = Twice(first);
    var shown = write(output.total, second);
    return shown;
}
int Twice(int n) {
    var sum = Add(n, n);
    return sum;
}
int Add(int x, int y) {
    /* 🧮 */ var result = x + y;
    return result;
}
"""


class DebugChecks(unittest.TestCase):
    dll = DEFAULT_DLL

    @classmethod
    def setUpClass(cls):
        (ROOT / "tmp").mkdir(exist_ok=True)
        scratch = tempfile.TemporaryDirectory(prefix="debug checks ", dir=ROOT / "tmp")
        cls.addClassCleanup(scratch.cleanup)
        cls.work = Path(scratch.name)
        # Keep UTF-16 positions observable and exercise a path with spaces.
        cls.nested = cls.work / "nested.msf"
        cls.nested.write_bytes(NESTED.replace("\n", "\r\n").encode("utf-8"))
        cls.nested.with_suffix(".app.json").write_text(json.dumps({
            "title": "Nested calls", "description": "Twice, twice",
            "inputs": [{"name": "number", "label": "Number", "value": 3}],
            "outputs": {"total": "Total"},
        }), encoding="utf-8")

    def sample(self, name, **delays):
        """Keep the original sources and policies. Only scale delays in temporary manifests."""
        path = self.work / f"{name}.msf"
        source = ROOT / "examples/apps" / path.name
        path.write_bytes(source.read_bytes())
        manifest = json.loads(source.with_suffix(".app.json").read_text(encoding="utf-8"))
        for item in manifest["inputs"]:
            if item["name"] in delays:
                item["delayMs"] = delays.pop(item["name"])
        self.assertFalse(delays, "unknown fixture input")
        path.with_suffix(".app.json").write_text(json.dumps(manifest), encoding="utf-8")
        return path

    def complete(self, path, *args, pause=None):
        with launch(self.dll, path, *args) as session:
            program = session.message()
            check_program(program, path)
            events = []
            # Each node starts and settles at most once, with one optional cancel request.
            for _ in range(3 * len(program["graph"]["nodes"]) + 2):
                event = session.message()
                events.append(event)
                if pause:
                    pause(session, event)
                if event["kind"] == "drain":
                    session.hold(0.08)
                    session.command("next")
                    session.end()
                    return program, events, check_trace(program, events)
                session.command("next")
            self.fail("no drain within the transition bound")

    def test_step_and_source(self):
        # Every operation here is synchronous. A missing step barrier cannot hide behind IO.
        program, events, _ = self.complete(self.nested, "number=-4", pause=lambda s, e: s.hold(0.05))
        self.assertEqual(program["manifest"]["inputs"][0]["value"], -4)
        self.assertEqual([e["kind"] for e in events], ["start", "ok"] * 4 + ["publish", "drain"])
        self.assertEqual([e["value"] for e in events if e["kind"] == "ok"], [-4, -8, -16, -16])
        self.assertEqual(events[-1]["value"], -16)
        sites, source = program["sites"], program["source"]
        self.assertEqual(site_text(source, sites["main/count"]), "var count = read(input.number);")
        for event, caller_line in zip((events[2], events[4]), (3, 4)):
            site = sites[event["id"]]
            self.assertEqual(site_text(source, site), "x + y")
            self.assertEqual(site["line"], 13)
            self.assertEqual(site["calls"], ["main", "Twice", "Add"])
            self.assertEqual(site["callLines"], [caller_line, 9])
        self.assertNotEqual(events[2]["id"], events[4]["id"])

    def test_concurrent_reads(self):
        path = self.sample("trip", flight=100, hotel=100, car=100)
        for limit in (1, 2, 3):
            with self.subTest(limit=limit):
                program, events, peak = self.complete(path, "--max-reads", str(limit))
                self.assertEqual(program["settings"]["maxReads"], limit)
                self.assertEqual(peak, limit)
                reads = [e for e in events if e["resource"] in {"flight", "hotel", "car"}]
                self.assertEqual([e["resource"] for e in reads if e["kind"] == "start"],
                                 ["flight", "hotel", "car"])
                self.assertEqual([e["kind"] for e in reads[:limit]], ["start"] * limit)
                self.assertEqual(events[-1]["value"], 550)

    def test_serial_failure(self):
        path = self.sample("trip-serial", flight=100)
        _, events, peak = self.complete(path, "--fail", "flight", "--max-reads", "3")
        self.assertEqual(peak, 1)
        self.assertEqual([(e["kind"], e["resource"]) for e in events[:2]],
                         [("start", "flight"), ("failed", "flight")])
        self.assertEqual(events[1]["error"], "injected")
        self.assertTrue(all(e["kind"] == "blocked" for e in events[2:-1]))
        self.assertEqual({e["resource"] for e in events[2:-1] if e["resource"]}, {"hotel", "car", "total"})
        self.assertIsNone(events[-1]["value"])

    def test_queued_release_and_retained_input(self):
        path = self.sample("slow-quote", number=80, remote=200)
        for quantity, result in [(4, 48), (10, 90)]:
            with self.subTest(quantity=quantity):
                program, events, peak = self.complete(path, f"number={quantity}", "--max-reads", "1")
                self.assertEqual(peak, 1)
                remote = [e for e in events if e["resource"] == "remote"]
                self.assertTrue(program["manifest"]["inputs"][1]["cancelable"])
                if quantity == 4:
                    self.assertEqual([e["kind"] for e in remote], ["canceled"])
                    self.assertEqual(remote[0]["error"], "unused before start")
                else:
                    self.assertEqual([e["kind"] for e in remote], ["start", "ok"])
                    self.assertEqual(remote[1]["value"], 8)
                self.assertEqual(events[-1]["value"], result)

    def test_last_consumer(self):
        path = self.sample("shared-quote", review=100, remote=800)
        for review in (0, 1):
            with self.subTest(review=review):
                _, events, _ = self.complete(path, f"review={review}")
                # Publishing the price does not release the supplier while review is undecided.
                visible = [(e["kind"], e["resource"], e["value"]) for e in events
                           if e["kind"] == "publish" or e["resource"] in {"remote", "review", "recorded"}]
                tail = ([("ok", "remote", 8), ("start", "recorded", None), ("ok", "recorded", 9)]
                        if review else [("skipped", "recorded", None), ("cancel-request", "remote", None),
                                        ("canceled", "remote", None)])
                self.assertEqual(visible, [
                    ("start", "remote", None), ("start", "review", None),
                    ("publish", "total", 48), ("ok", "review", review), *tail,
                ])
                self.assertEqual(events[-1]["value"], 48)

    def test_live_pause_changes_demand_race(self):
        # Once the timer is active, hold the next synchronous step long enough for
        # it to settle. Only the live session can change its outcome during this pause.
        delay_ms = 500
        path = self.sample("quote", remote=delay_ms)

        def hold_after_admission(session, event):
            if event["kind"] == "start" and event["id"] == "main/handling":
                session.hold(3 * delay_ms / 1000)

        canceled = ["cancel-request", "canceled"]
        cases = [
            (False, None, canceled),
            (False, hold_after_admission, ["failed"]),
            (True, hold_after_admission, canceled),
        ]
        for recorded, pause, outcome in cases:
            with self.subTest(recorded=recorded, paused=bool(pause)):
                options = ["--record"] if recorded else []
                program, events, _ = self.complete(path, "--fail", "remote", *options, pause=pause)
                self.assertIs(program["recorded"], recorded)
                starts = [e["id"] for e in events if e["kind"] == "start"]
                self.assertLess(starts.index("main/supplierRate"), starts.index("main/handling"))
                visible = [e["kind"] for e in events if e["resource"] == "remote" or e["kind"] == "publish"]
                self.assertEqual(visible, ["start", "publish", *outcome])
                self.assertEqual(events[-1]["value"], 48)

    def test_publication_survives_late_error(self):
        path = self.sample("quote", remote=750)
        program, events, _ = self.complete(path, "number=9", "--ignore-cancel", "remote", "--fail", "remote")
        self.assertEqual(program["settings"]["ignoreCancel"], "remote")
        self.assertEqual(program["settings"]["fail"], "remote")
        visible = [(e["kind"], e["value"], e["error"]) for e in events
                   if e["resource"] == "remote" or e["kind"] in {"publish", "drain"}]
        self.assertEqual(visible, [
            ("start", None, None), ("publish", 108, None), ("cancel-request", None, None),
            ("failed", None, "injected"), ("drain", 108, None),
        ])

    def test_stop_and_eof(self):
        # A provider is already active when the debugger is stopped at the next start.
        path = self.sample("trip", flight=200)
        for command in ("stop", None):
            with self.subTest(command=command), launch(self.dll, path) as session:
                check_program(session.message(), path)
                for resource in ("flight", "hotel"):
                    event = session.message()
                    self.assertEqual((event["kind"], event["resource"]), ("start", resource))
                    session.command("next" if resource == "flight" else command)
                session.end()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("dll", nargs="?", type=Path, default=DEFAULT_DLL, help="path to a built Apps.dll")
    DebugChecks.dll = parser.parse_args().dll.resolve()
    if not DebugChecks.dll.is_file():
        parser.error(f"build the Apps project first, missing {DebugChecks.dll}")
    unittest.main(argv=[__file__], verbosity=2)
