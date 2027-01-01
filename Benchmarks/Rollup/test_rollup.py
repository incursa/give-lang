"""Replay checks against a completed local capture. Never edit the evidence."""
import copy
import json
import os
import unittest
from unittest.mock import patch

import run


class CaptureTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.addClassCleanup(os.chdir, os.getcwd())
        os.chdir(run.ROOT)
        if not run.RAW.exists():
            raise unittest.SkipTest("measure the rollup before testing capture replay")
        cls.raw = json.loads(run.RAW.read_bytes())
        cls.cases = run.fixtures(verify=True)
        cls.report = run.summarize(cls.raw, cls.cases)

    def test_report_and_counts(self):
        self.assertEqual(self.report, json.loads(run.MORE.read_bytes()))
        self.assertEqual(len(self.report["rows"]), 2)
        for row, (n, accepted, cents) in zip(self.report["rows"], [
                (65536, 32762, 73817157), (49152, 24605, 55456008)], strict=True):
            self.assertEqual(row["work"], dict(partitions=4, rows=n, accepted=accepted,
                                               groups=16, revenue_cents=cents))
            for engine in run.COMMANDS:
                self.assertEqual(len(row[engine]), 9)
                self.assertGreater(min(row[engine]), 0)

    def test_reject_corruption(self):
        changes = {
            "discard output": lambda r: r["launches"][0].update(stdout=""),
            "measured output": lambda r: r["launches"][3].update(stdout="0,0,0\n"),
            "clock": lambda r: r["launches"][5].update(ns=0),
            "missing launch": lambda r: r["launches"].pop(),
            "duplicate launch": lambda r: r["launches"].append(r["launches"][-1]),
            "order": lambda r: r["launches"].reverse(),
            "assembly": lambda r: r["pins"]["files"].update({"tmp/rollup/jit/OrderRules.dll": ""}),
            "input": lambda r: r["cases"][run.CASES[0]].update(input_sha256=""),
        }
        # Load actual pins once. Corrupt each copy independently.
        with patch.object(run, "pins", return_value=self.raw["pins"]):
            for name, change in changes.items():
                raw = copy.deepcopy(self.raw)
                with self.subTest(name=name):
                    change(raw)
                    with self.assertRaises(ValueError):
                        run.summarize(raw, self.cases)

    def test_first_launch_discarded(self):
        raw = copy.deepcopy(self.raw)
        for trial in raw["launches"]:
            if trial["block"] == -1:
                trial["ns"] = 1
        self.assertEqual(run.summarize(raw, self.cases), self.report)


if __name__ == "__main__":
    unittest.main()
