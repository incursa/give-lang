"""Recompute the two-clock counters, allocations and all comparisons from raw rows."""
from contextlib import redirect_stdout
from io import StringIO
import unittest
from unittest.mock import patch

import replay30 as r
import report30


def mid(points):
    values = sorted(points)
    k = len(values) // 2
    return (values[k] + values[k - 1]) / 2


class Offline(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        r.guard()
        cls.data = r.read()
        with patch.object(r.a, "files", side_effect=AssertionError("private build")), \
             patch.object(r.a.old, "launch", side_effect=AssertionError("deployment")), \
             patch.object(r.plan, "verify_sources", side_effect=AssertionError("historic sources")):
            cls.result = r.summarize(cls.data)

    def test_raw_pairs(self):
        cells = self.result["cells"]
        observed = {}
        for i in range(288):
            row = self.data["capture"][f"row-{i:04}.json"]
            b, mode, rt, build, arm = row["key"]
            self.assertEqual(b, 1 + i // 24)
            lines = row["output"].splitlines()
            batches = [list(map(int, line.split("|"))) for line in lines[3:19]]
            wall, user, system, allocated = zip(*batches, strict=True)
            absolute = cells[mode + "/" + rt]["absolute"][build + "/" + arm]
            expected = dict(ns=mid(wall)/8192, throughput=131072*10**9/sum(wall),
                            cpu_ns=(sum(user) + sum(system))*1000/131072,
                            managed_bytes=sum(allocated)/131072)
            for k, v in expected.items():
                self.assertEqual(absolute[k]["raw"][b-1], v)
            self.assertEqual(mid(map(int, lines[20].split(","))), 0)
            for k in ("pending_limited", "elapsed_limited"):
                self.assertIn(b, absolute[k])
            observed[mode + "/" + rt, build, arm, b] = expected
        self.assertEqual(len(observed), 288)
        for name, cell in cells.items():
            pairs = [(("async03", arm), ("base36", arm), changes)
                     for arm, changes in cell["builds"].items()]
            for key, changes in cell["give_over"].items():
                version, arm = key.split("/")
                pairs.append(((version, "give"), (version, arm), changes))
            self.assertEqual(len(pairs), 7)
            for a, b, changes in pairs:
                left = [observed[name, a[0], a[1], i] for i in range(1, 13)]
                right = [observed[name, b[0], b[1], i] for i in range(1, 13)]
                ratios = [x["ns"]/y["ns"] for x, y in zip(left, right)]
                delta = [x["managed_bytes"]-y["managed_bytes"] for x, y in zip(left, right)]
                self.assertEqual(changes["bytes"]["raw"], delta)
                self.assertEqual(changes["cpuRatio"]["raw"], [x["cpu_ns"]/y["cpu_ns"] for x, y in zip(left, right)])
                t = changes["ratio"]
                self.assertEqual(t["raw"], ratios)
                lo, hi = sorted(ratios)[2], sorted(ratios)[9]
                self.assertEqual((t["low"], t["median"], t["high"]), (lo, mid(ratios), hi))
                self.assertEqual(t["flag"], (lo > 1 or hi < 1) and (mid(ratios) >= 1.05 or mid(ratios) <= .95))
                self.assertEqual(t["possibleSlowdown"], hi >= 1.05)
                self.assertEqual(t["orderSplit"], (mid(ratios[::2])-1)*(mid(ratios[1::2])-1) < 0)

    def test_report(self):
        self.assertEqual(r.sha(r.encode(self.result)), report30.SUMMARY)
        out = StringIO()
        with redirect_stdout(out):
            report30.render(self.result)
        self.assertEqual(out.getvalue().encode(), (r.HERE / "Slot30.md").read_bytes())
        cells = self.result["cells"]
        self.assertEqual(sum(d["ratio"]["orderSplit"] for c in cells.values()
                             for d in c["builds"].values()), 3)
        self.assertFalse(any(c["control_drift"] for c in cells.values()))
        self.assertFalse(any(d["ratio"]["flag"] or d["ratio"]["possibleSlowdown"]
                             for c in cells.values() for d in c["builds"].values()))
        self.assertTrue(all(d["ratio"]["flag"] and d["ratio"]["low"] > 1
                            for c in cells.values() for d in c["give_over"].values()))

    def test_refusals(self):
        capture = self.data["capture"]
        first = capture["row-0000.json"]
        for bad in (dict(key=capture["row-0001.json"]["key"]), dict(code=1), dict(error="bad"),
                    dict(output=first["output"].replace("2048|2048|", "2048|2047|", 1))):
            with self.assertRaises(ValueError):
                r.check(dict(self.data, capture={**capture, "row-0000.json": first | bad}))
        with self.assertRaises(ValueError):
            r.check(dict(self.data, receipt="{}"))
        with self.assertRaises(ValueError):
            r.check(dict(self.data, manifest={}))


if __name__ == "__main__":
    r.guard()
    unittest.main()
