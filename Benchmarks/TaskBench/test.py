"""Run after run.py, using its prebuilt host and graph evidence."""
import json
import subprocess
import unittest

import run as tb


class TaskBenchChecks(unittest.TestCase):
    def test_boundary(self):
        for shape in [("trivial", 1, 1), ("trivial", 15, 17), ("no_comm", 1, 255)]:
            with self.subTest(shape=shape):
                listing = tb.run(*tb.upstream(shape, 0, 2, True))
                doc = json.loads(tb.run(tb.HOST, "check", *shape, 0, 1, 1))
                totals = tb.compare(shape, listing, doc)
                self.assertEqual(totals["tasks"], shape[1] * shape[2])
                self.assertEqual(totals["sinks"], 1 if shape[0] == "no_comm" else totals["tasks"])
        rejected = subprocess.run([tb.HOST, "check", "trivial", "16", "16", "0", "1", "1"],
                                  capture_output=True, text=True, env=tb.ENV)
        self.assertEqual(rejected.returncode, 2)
        self.assertIn("completion slot", rejected.stderr)
        self.assertFalse(rejected.stdout)

    def test_reject_mutations(self):
        shape = ("stencil_1d_periodic", 8, 16)
        key = "-".join(map(str, shape))
        listing = (tb.OUT / "reference" / (key + ".txt")).read_text()
        plan = (tb.OUT / "plans" / (key + ".json")).read_text()
        doc = json.loads(plan)
        self.assertEqual(tb.compare(shape, listing, doc), dict(tasks=128, edges=360, sinks=8))
        for index, field, change in [(8, "inputs", list.reverse), (8, "inputs", list.pop),
                                     (-1, "after", list.pop)]:
            with self.subTest(index=index, field=field, change=change):
                altered = json.loads(plan)
                change(altered["exports"][0]["plan"]["steps"][index]["activity"][field])
                with self.assertRaises(ValueError):
                    tb.compare(shape, listing, altered)
        # Keep the forward listing intact and break an independent reverse edge.
        broken = listing.replace("Reverse Dependencies:\n          Point 0: 0 ",
                                 "Reverse Dependencies:\n          Point 0: ", 1)
        with self.assertRaisesRegex(ValueError, "asymmetric"):
            tb.compare(shape, broken, doc)

    def test_exact_work(self):
        for shape in tb.SHAPES:
            with self.subTest(shape=shape):
                key = "-".join(map(str, shape))
                expected = tb.compare(shape, (tb.OUT / "reference" / (key + ".txt")).read_text(),
                                      json.loads((tb.OUT / "plans" / (key + ".json")).read_text()))
                row = tb.measure_a(shape, 128, 3, expected)
                for samples in row["ticks"].values():
                    self.assertEqual(len(samples), 3)
                    self.assertGreater(min(samples), 0)
                for variant, audit in row.get("schedulerAudit", {}).items():
                    self.assertEqual(audit["Completed"], expected["tasks"] + 1)
                    self.assertEqual(audit["Skipped"] + audit["Blocked"], 0)
                    self.assertLessEqual(audit["Peak"], int(variant[-1]))
                    if shape[0] == "no_comm" or variant == "cpu1":
                        self.assertEqual(audit["Queued"], 0)
                        self.assertEqual(audit["Peak"], 1)


if __name__ == "__main__":
    unittest.main(verbosity=2)
