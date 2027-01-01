import copy
import tempfile
import unittest
from pathlib import Path

import report
import run


class Replay(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.inputs = {c: run.oracle(c) for c in run.cases()}
        cls.old, cls.new = [report.read_bundle(run.HERE / "evidence" / (key + ".json.gz"), pin)
                            for key, pin in report.ARCHIVES.items()]

    def test_pair(self):
        old, new, delta = report.compare(self.old, self.new, self.inputs)
        for capture in (old, new):
            self.assertEqual((108, 64), (capture["checked_launches"], capture["timed_launches"]))
            self.assertEqual(16, len(capture["rows"]))
            self.assertEqual(1, sum(r["disagreement"] for r in capture["rows"]))
            self.assertFalse(capture["eligible"])
        self.assertFalse(any("/lib/" in f for f in delta["changed_files"]))
        self.assertEqual(6, sum(r["variable"] for r in delta["rows"]))
        self.assertEqual(1, sum(r["shift"] for r in delta["rows"]))

    def test_prefix(self):
        checks = {(c.family, c.name): report.work(c, values[0]) for c, values in self.inputs.items()}
        self.assertEqual(16384, checks["Settlement", "sparse"]["decoded"])
        self.assertEqual("overflow", checks["Settlement", "overflow"]["status"])
        self.assertTrue(checks["Settlement", "malformed"]["status"].startswith("At byte 5:"))
        self.assertEqual(2, checks["Alerts", "sink"]["published"])
        self.assertEqual(16, checks["Dispatch", "decision"]["committed"])
        self.assertEqual(20, checks["Dispatch", "commit"]["committed"])
        for c in self.inputs:
            if c.family == "Alerts" and c.queries:
                self.assertEqual(len(c.data)-1, checks[c.family, c.name]["read_bytes"])

    def test_corruption(self):
        with tempfile.TemporaryDirectory() as root:
            path = Path(root) / "bad.gz"
            path.write_bytes(b"bad archive")
            with self.assertRaisesRegex(ValueError, "digest"):
                report.read_bundle(path, next(iter(report.ARCHIVES.values())))

    def test_tampering(self):
        for label in ("order", "incomplete", "work", "clock", "failure", "control", "trace", "first"):
            data = copy.deepcopy(self.old)
            first = data["A"][0]
            if label == "order":
                data["A"].reverse()
            if label == "incomplete":
                data["B"].pop()
            if label == "work":
                first["stdout"] = first["stdout"].replace("|32768|", "|32767|")
            if label in ("clock", "first"):
                lines = first["stdout"].splitlines()
                i = 1 if label == "first" else 6
                lines[i] = "0|" + lines[i].split("|", 1)[1]
                first["stdout"] = "\n".join(lines)
            if label == "failure":
                first["exit"] = 1
            if label == "control":
                data["pins"]["controls"]["DOTNET_PROCESSOR_COUNT"] = "2"
            if label == "trace":
                data["check"][-5]["stdout"] = data["check"][-5]["stdout"].replace("0:0,", "0:1,")
            with self.subTest(label=label), self.assertRaises(ValueError):
                report.summarize(data, self.inputs)

    def test_host_drift(self):
        data = copy.deepcopy(self.new)
        data["pins"]["host"]["cpu"] = "Other"
        with self.assertRaisesRegex(ValueError, "host"):
            report.compare(self.old, data, self.inputs)


if __name__ == "__main__":
    unittest.main()
