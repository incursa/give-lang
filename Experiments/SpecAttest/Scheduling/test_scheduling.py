# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Small counterexamples for scheduling checks. No CLI or timing dependency."""

import json
import unittest

from observations import probes, verify
from scheduling import APPS, HERE, INVALID


def validate(name, sequence, result, success=True):
    case = next(c for c in probes() if c.name == name)
    if case.app.startswith("trip"):
        reads = ["flight", "hotel", "car"]
    elif case.app == "immediate":
        reads = ["waiting", "fast"]
    else:
        reads = ["number", "remote"]
    package = {
        "manifest": {"inputs": [{"name": n, "delayMs": 0 if n == "fast" else 1} for n in reads]},
        "graph": {"nodes": [{"id": n, "resource": n} for n in reads + ["total"]],
                  "outputs": {"result": "total"}},
    }
    events = []
    for item in sequence:
        kind, site, *rest = item
        error = {"failed": "injected", "unused": "unused before start"}.get(kind)
        events.append(dict(kind="canceled" if kind == "unused" else kind, id=site, resource=site,
                           value=rest[0] if rest else None, error=error, ms=0))
    events.append(dict(kind="drain", id="total", resource=None, value=result, error=None, ms=0))
    verify(case, package, dict(success=success, result=result, events=events))


def write(value):
    return [("start", "total"), ("ok", "total", value), ("publish", "total", value)]


FLIGHT = [("start", "flight"), ("ok", "flight", 300)]
HOTEL = [("start", "hotel"), ("ok", "hotel", 180)]
CAR = [("start", "car"), ("ok", "car", 70)]
NUMBER = [("start", "number"), ("ok", "number", 4)]
REMOTE = [("start", "remote"), ("ok", "remote", 8)]


class SchedulingTests(unittest.TestCase):
    def test_cap_and_overlap(self):
        two = FLIGHT[:1] + CAR + HOTEL + FLIGHT[1:] + write(550)
        validate("trip_2", two, 550)
        with self.assertRaisesRegex(ValueError, "limit exceeded"):
            validate("trip_1", two, 550)
        with self.assertRaisesRegex(ValueError, "expected peak"):
            validate("trip_3", two, 550)

    def test_serial_permission(self):
        serial = FLIGHT + HOTEL + CAR + write(550)
        for n in (1, 2, 3):
            validate("serial_" + str(n), serial, 550)
        with self.assertRaisesRegex(ValueError, "serial order"):
            validate("serial_3", HOTEL + FLIGHT + CAR + write(550), 550)

    def test_failure_releases_capacity_without_granting_permission(self):
        fault = [("start", "flight"), ("failed", "flight")]
        blocked = [("blocked", "total")]
        serial = fault + [("blocked", "hotel"), ("blocked", "car")] + blocked
        parallel = fault + HOTEL + CAR + blocked
        validate("serial_fault_1", serial, None, False)
        validate("trip_fault_1", parallel, None, False)
        with self.assertRaises(ValueError):
            validate("trip_fault_1", serial, None, False)
        with self.assertRaises(ValueError):
            validate("serial_fault_1", parallel, None, False)

    def test_unavailable_write_is_blocked(self):
        fault = [("start", "flight"), ("failed", "flight")]
        with self.assertRaisesRegex(ValueError, "did not block total"):
            validate("trip_fault_1", fault + HOTEL + CAR + [("skipped", "total")], None, False)

    def test_optional_never_admitted(self):
        unused = [("unused", "remote")]
        validate("queued", NUMBER + unused + write(48), 48)
        for trace in (unused + NUMBER, NUMBER, NUMBER + REMOTE, NUMBER + [("canceled", "remote")],
                      NUMBER + [("cancel-request", "remote")] + unused):
            with self.assertRaises(ValueError):
                validate("queued", trace + write(48), 48)

    def test_active_stop_requires_decision(self):
        both = NUMBER[:1] + REMOTE[:1]
        decision = [("ok", "number", 9)]
        stop = [("cancel-request", "remote")]
        finish = [("canceled", "remote")] + write(108)
        validate("active", both + decision + stop + finish, 108)
        for trace in (both + decision + finish, both + stop + decision + finish):
            with self.assertRaises(ValueError):
                validate("active", trace, 108)

    def test_late_failure_and_publication(self):
        prefix = NUMBER[:1] + REMOTE[:1] + NUMBER[1:] + [("cancel-request", "remote")]
        fault = [("failed", "remote")]
        validate("ignored_fault", prefix + write(48) + fault, 48, False)
        with self.assertRaisesRegex(ValueError, "delayed publication"):
            validate("ignored_fault", prefix + fault + write(48), 48, False)
        with self.assertRaisesRegex(ValueError, "whole-program"):
            validate("ignored_fault", prefix + write(48) + fault, 48)

    def test_no_capacity_for_immediate_work_needed(self):
        waiting = [("start", "waiting"), ("ok", "waiting", 2)]
        fast = [("start", "fast"), ("ok", "fast", 7)] + write(7)
        validate("immediate", waiting[:1] + fast + waiting[1:], 7)
        with self.assertRaisesRegex(ValueError, "immediate work waited"):
            validate("immediate", waiting + fast, 7)

    def test_opt_out_and_external(self):
        for name in ("timer_opt_out", "ordinary_provider"):
            validate(name, NUMBER + write(48) + REMOTE, 48)
            with self.assertRaises(ValueError):
                validate(name, NUMBER + write(48) + [("unused", "remote")], 48)

    def test_unique_cases_and_links(self):
        cases = list(probes())
        self.assertEqual(len({c.name for c in cases}), len(cases))
        self.assertEqual({c.app for c in cases}, set(APPS))
        self.assertEqual(len(cases) + len(APPS) + len(INVALID), 35)
        records = HERE / "records"
        spec = json.loads((records / "SPEC-MSH-SCHED.json").read_text())
        rules = {r["id"]: r for r in spec["requirements"]}
        ids = {f"REQ-MSH-SCHED-{i:04d}" for i in {c.group for c in cases} | {4, 5}}
        self.assertEqual(set(rules), ids)
        for key in ids:
            ver = key.replace("REQ-", "VER-")
            self.assertEqual(rules[key]["trace"]["verified_by"], [ver])
            record = json.loads((records / (ver + ".json")).read_text())
            self.assertEqual((record["artifact_id"], record["verifies"]), (ver, [key]))


if __name__ == "__main__":
    unittest.main()
