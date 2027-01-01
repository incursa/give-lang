"""Offline checks of eligibility, evidence integrity and clock separation."""
import copy
import math
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import series


class SurveyTests(unittest.TestCase):
    def setUp(self):
        self.folder = tempfile.TemporaryDirectory(dir=series.ROOT / "tmp")
        self.addCleanup(self.folder.cleanup)
        self.root = Path(self.folder.name).resolve()
        self.src = self.root / "tmp/raw"
        self.src.parent.mkdir()
        self.src.write_bytes(b"measurement")
        mock = patch.object(series, "ROOT", self.root)
        mock.start()
        self.addCleanup(mock.stop)
        self.s = object.__new__(series.Series)
        self.s.data = dict(schema=series.SCHEMA, host={}, host_sha256=series.canonical({}),
                           metrics=[], evidence_sha256={})
        self.s.file(self.src)

    def add(self, values, boundary="search", reason=""):
        self.s.add("queens", "n12", "direct", boundary, 2, {"size": 12}, {"solutions": 14200},
                   values, self.src, reason)
        return self.s.data["metrics"][-1]

    def test_clock_separation(self):
        a = self.add([10, 11, 11, 12, 10])
        b = self.add([60, 62, 59, 60, 62], "process")
        self.assertNotEqual(a["id"], b["id"])
        self.assertEqual(a["work_sha256"], b["work_sha256"])
        self.assertEqual((a["min"], a["median"], a["max"]), (10, 11, 12))
        series.assess(self.s.data)

    def test_eligibility(self):
        self.assertFalse(self.add([1, 2, 3])["comparable"])
        self.assertFalse(self.add([1] * 7, reason="control")["comparable"])
        self.assertTrue(self.add([1] * 5)["comparable"])
        self.assertTrue(series.stats([10] * 9 + [13])["variable"])
        self.assertFalse(series.stats([0] * 5)["variable"])

    def test_bad_samples(self):
        for value in ([], [math.nan], [math.inf], [True], [-1]):
            with self.assertRaises(ValueError):
                series.stats(value)

    def test_tampered_evidence(self):
        self.add([2] * 5)
        self.src.write_bytes(b"different")
        with self.assertRaisesRegex(ValueError, "raw evidence changed"):
            series.assess(self.s.data)

    def test_changed_work_or_summary(self):
        row = self.add([3] * 5)
        for key, value in (("work", {}), ("median", 1), ("samples", [1]), ("variable", True)):
            bad = copy.deepcopy(self.s.data)
            bad["metrics"][0][key] = value
            with self.assertRaises(ValueError):
                series.assess(bad)
        self.s.data["metrics"].append(row)
        with self.assertRaisesRegex(ValueError, "duplicate"):
            series.assess(self.s.data)

    def test_digest_order(self):
        self.assertEqual(series.canonical({"a": 1, "b": 2}), series.canonical({"b": 2, "a": 1}))


if __name__ == "__main__":
    unittest.main()
