# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Handwritten observations and counterexamples, independent of Apps.dll."""

import io
import json
import tempfile
import unittest
from contextlib import redirect_stderr
from pathlib import Path
from unittest.mock import patch

import gate
from cases import cases
from oracle import verify


def event(kind, resource=None, value=None, error=None):
    return dict(kind=kind, resource=resource, id="main/" + (resource or "calc"),
                value=value, error=error, ms=0)


def pair(resource, value):
    return [event("start", resource), event("ok", resource, value)]


def check(app, name, result, success, events):
    case = next(c for c in cases() if (c.app, c.name) == (app, name))
    verify(case, dict(result=result, success=success, events=events + [event("drain", value=result)]))


class OracleTests(unittest.TestCase):
    def test_calculator(self):
        inputs = pair("left", 6) + pair("op", 3) + pair("right", 7)
        trace = inputs + pair("answer", 42) + [event("publish", "answer", 42)]
        check("calculator", "default", 42, True, trace)
        for broken in (trace[:-1], trace[1:], trace + trace[-1:], trace + [event("start", "extra")],
                       trace[:1] + trace, trace[-3:-1] + inputs + trace[-1:],
                       trace[:-1] + [event("publish", "left", 42)]):
            with self.assertRaises(ValueError):
                check("calculator", "default", 42, True, broken)

    def test_bool_is_not_an_integer(self):
        with self.assertRaisesRegex(ValueError, "expected result"):
            check("calculator", "quotient", False, True, [])

    def test_modeled_error(self):
        trace = pair("left", 7) + pair("op", 4) + pair("right", 0) + [
            event("start"), event("failed", error="division by zero"), event("blocked", "answer")]
        check("calculator", "zero_div", None, False, trace)
        trace[-2]["error"] = "explicit"
        with self.assertRaisesRegex(ValueError, "division by zero"):
            check("calculator", "zero_div", None, False, trace)

    def test_cancel_and_late_settlement(self):
        remote = event("start", "remote")
        request = event("cancel-request", "remote")
        stop = event("canceled", "remote")
        number = pair("number", 4)
        publish = pair("total", 48) + [event("publish", "total", 48)]
        prefix = [remote] + number + publish + [request]
        check("quote", "default_quote", 48, True, prefix + [stop])
        check("quote", "ignored", 48, True, prefix + [event("ok", "remote", 8)])
        failed = prefix + [event("failed", "remote", error="injected")]
        check("quote", "ignored_failure", 48, False, failed)
        with self.assertRaisesRegex(ValueError, "incorrect success"):
            check("quote", "ignored_failure", 48, True, failed)
        for broken in (prefix, prefix[:-1] + [stop], prefix + [request, stop],
                       [remote, request] + number + publish + [stop]):
            with self.assertRaises(ValueError):
                check("quote", "default_quote", 48, True, broken)

    def test_last_consumer(self):
        prefix = (pair("units", 4) + [event("start", "remote"), event("start", "review")]
                  + pair("total", 48) + [event("publish", "total", 48)])
        release = event("ok", "review", 0)
        request = event("cancel-request", "remote")
        stop = event("canceled", "remote")
        check("shared-quote", "release_last", 48, True, prefix + [release, request, stop])
        with self.assertRaisesRegex(ValueError, "premature cancellation"):
            check("shared-quote", "release_last", 48, True, prefix + [request, release, stop])

    def test_retained_demand(self):
        trace = pair("number", 4) + pair("remote", 8) + pair("total", 12) + [event("publish", "total", 12)]
        check("shared", "shared_demand", 12, True, trace)
        trace.insert(3, event("cancel-request", "remote"))
        with self.assertRaisesRegex(ValueError, "unexpected cancellation"):
            check("shared", "shared_demand", 12, True, trace)

    def test_serial_and_parallel(self):
        standard, express = pair("standard", 12), pair("express", 3)
        first, second = pair("standardamount", 60), pair("expressamount", 24)
        total = pair("total", 84) + [event("publish", "total", 84)]
        serial = standard + first + express + second + total
        parallel = standard[:1] + express + second + standard[1:] + first + total
        for app, good, bad in (("dashboard", parallel, serial), ("dashboard-serial", serial, parallel)):
            check(app, "success", 84, True, good)
            with self.assertRaises(ValueError):
                check(app, "success", 84, True, bad)
        with self.assertRaisesRegex(ValueError, "premature total"):
            check("dashboard-serial", "success", 84, True, standard + first + express + total + second)

    def test_independent_write(self):
        start, fail = event("start", "standard"), event("failed", "standard", error="injected")
        parallel = [start] + pair("express", 3) + [fail] + pair("expressamount", 24)
        check("dashboard", "standard_fault", None, False, parallel)
        check("dashboard-serial", "standard_fault", None, False, [start, fail])
        with self.assertRaises(ValueError):
            check("dashboard-serial", "standard_fault", None, False, parallel)
        with self.assertRaises(ValueError):
            check("dashboard", "standard_fault", None, False, parallel[:-2])

    def test_duplicate_keys(self):
        with self.assertRaisesRegex(ValueError, "duplicate"):
            json.loads('{"result": 1, "result": 2}', object_pairs_hook=gate.unique)

    def test_missing_builds_preserve_independent_failures(self):
        scratch = gate.ROOT / "tmp"
        scratch.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=scratch) as folder, redirect_stderr(io.StringIO()):
            with patch.object(gate, "invoke", side_effect=ValueError("build refused")):
                groups = gate.execute(Path(__file__), Path(folder))
        self.assertEqual(len(groups[1]), 7)
        self.assertTrue(all(e["status"] == "failed" for e in groups[1]))

    def test_records_match_groups(self):
        entries = list(cases())
        self.assertEqual(len(entries), len({(c.app, c.name) for c in entries}))
        groups = {1, 8} | {c.rule for c in entries}
        records = gate.HERE / "records"
        spec = json.loads((records / "SPEC-MSH-APPS.json").read_text())
        requirements = {r["id"]: r for r in spec["requirements"]}
        evidence = gate.snapshot({k: [] for k in groups})
        self.assertEqual(set(requirements), {r["requirement_id"] for r in evidence["requirements"]})
        for key, req in requirements.items():
            ver = key.replace("REQ-", "VER-")
            self.assertEqual(req["trace"]["verified_by"], [ver])
            record = json.loads((records / (ver + ".json")).read_text())
            self.assertEqual((record["artifact_id"], record["verifies"]), (ver, [key]))


if __name__ == "__main__":
    unittest.main()
