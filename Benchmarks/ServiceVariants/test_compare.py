"""Exercise the balance of the schedule and the analyzer using synthetic process outputs."""
from collections import Counter
from itertools import permutations
import unittest

from compare import ARMS, BUILDS, SELECTED, schedule, summarize
from controls import IDS, N, header, run
from study import expected


class Series(unittest.TestCase):
    def test_order(self):
        order = list(schedule())
        self.assertEqual(len(set(order)), 432)
        for i in range(0, len(order), 72):
            self.assertEqual([k[1:] for k in order[i:i+36]], [k[1:] for k in order[i+36:i+72][::-1]])
        for cell in SELECTED:
            for parity in (0, 1):
                names = [a for b, m, rt, label, a in order
                         if b % 2 == parity and (m, rt) == cell and label == "candidate"]
                self.assertEqual(Counter(zip(*[iter(names)] * 3)), dict.fromkeys(permutations(ARMS), 1))

    def test_contrasts(self):
        zeros = ",".join(["0"] * N)
        def row(key):
            block, mode, rt, build, arm = key
            edit = int(build == "candidate" and arm == "give")
            ns = 10 * (1 + ARMS.index(arm)) - edit * 3
            size = 10 - edit
            text = "\n".join([header(rt), expected(mode)[0], "1000000000|1000000|500",
                              *([f"{ns * N * 4}|41|0|{size*N*4}"] * 16), zeros, zeros, run.sha(IDS)])
            return dict(key=list(key), output=text, code=0, error="")
        rows = list(map(row, schedule()))
        cells = summarize(rows)
        self.assertEqual(len(cells), 6)
        for cell in cells:
            g = cell["builds"]["give"]
            self.assertTrue(g["ratio"]["flag"])
            self.assertAlmostEqual(g["ratio"]["median"], .9)
            self.assertEqual(g["bytes"]["median"], -1)
            self.assertAlmostEqual(cell["residuals"]["give-matched"]["change_ns"]["median"], -3)
            self.assertTrue(cell["builds"]["matched"]["ratio"]["unresolved"])
        with self.assertRaises(ValueError):
            summarize(rows[:-1])
        rows[0]["code"] = 1
        with self.assertRaises(ValueError):
            summarize(rows)


if __name__ == "__main__":
    unittest.main()
