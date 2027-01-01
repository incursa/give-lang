"""Rejection tests over captured evidence. No benchmark process is started."""
import copy
import json
import unittest

import pipelines
import queens
import score
from metrics import stats
from queens import OUT, TMP


class Statistics(unittest.TestCase):
    def test_summary(self):
        self.assertEqual(stats([3] * 9)["median"], 3)
        self.assertFalse(stats([3] * 9)["variable"])
        self.assertTrue(stats([3] * 8 + [4])["variable"])
        for bad in [0, -1, True, float("nan"), float("inf")]:
            with self.assertRaises(ValueError):
                stats([1] * 8 + [bad])
        for length in [8, 10]:
            with self.assertRaises(ValueError):
                stats([1] * length)


@unittest.skipUnless((OUT / "queens.json").exists(), "requires the staged raw reports")
class Evidence(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.q = json.loads((OUT / "queens.json").read_bytes())
        cls.p = json.loads((TMP / "pipelines.json").read_bytes())
        cls.d = json.loads((score.SURVEY / "matched.out").read_bytes())
        cls.a = json.loads((score.SURVEY / "matchedaudit.out").read_bytes())

    def test_checks_and_counts(self):
        self.assertEqual(len(list(score.queens_rows(self.q))), 14)
        self.assertEqual(len(list(score.parsec_rows(self.d, self.a))), 24)
        self.assertEqual(len(score.pipeline_rows(self.p)), 9)

    def test_queens_wrong_work_or_runtime(self):
        key, row = next((k, r) for k, r in zip(queens.order(), self.q["rows"]) if k[2] == "aot")
        for field, bad in [("solutions", 0), ("pairs", 1), ("mapThreads", 0), ("runtime", "10.0.10"),
                           ("dynamicCode", True), ("processors", 3), ("ticks", 0), ("frontier", 755)]:
            copy_row = copy.deepcopy(row)
            copy_row["output"][field] = bad
            with self.assertRaises(ValueError):
                queens.validate(copy_row, key)

    def test_queens_bad_native(self):
        key, row = next((k, r) for k, r in zip(queens.order(), self.q["rows"]) if k[2] == "bots-omp")
        with self.assertRaises(ValueError):
            queens.validate(row | dict(row=row["row"].replace("successful", "UNSUCCESSFUL")), key)
        with self.assertRaises(ValueError):
            queens.validate(row | dict(B_process_ns=1), key)

    def test_queens_order_probes_and_pins(self):
        for field in ("rows", "probes", "files"):
            doc = copy.deepcopy(self.q)
            if field == "rows":
                doc["rows"].pop(0)
            elif field == "files":
                doc["files"].clear()
            else:
                doc["probes"][2]["observed"]["explicit_completed"] -= 1
            with self.assertRaises(ValueError):
                score.check_queens(doc)

    def test_parsec(self):
        for d, a in [(self.d | dict(repeat=8), self.a),
                     (self.d, self.a | dict(report_sha256="bad")),
                     (self.d, self.a | dict(warnings=["mismatched runtime"]))]:
            with self.assertRaises(ValueError):
                list(score.parsec_rows(d, a))

    def test_pipelines(self):
        for case in pipelines.CASES:
            doc = copy.deepcopy(self.p)
            row = next(r for r in doc["launches"] if r["case"] == case and r["engine"] == "aot")
            row["stdout"] = "0 0\n"
            with self.assertRaises(ValueError):
                score.pipeline_rows(doc)
        for field, val in [("files", {}), ("controls", {}), ("rows", [])]:
            with self.assertRaises(ValueError):
                score.pipeline_rows(self.p | {field: val})


if __name__ == "__main__":
    unittest.main()
