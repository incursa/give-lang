"""No service launches. Verify ordering and the analyzer with synthetic data."""
from collections import Counter
from itertools import permutations
import unittest

from campaign import ARMS, CASES, IDS, ORDER, expected, header, run, summarize


class BalanceStudy(unittest.TestCase):
    def test_balance(self):
        self.assertEqual(len(ORDER), 288)
        self.assertEqual(len(set(ORDER)), 288)
        self.assertEqual(set(CASES), {(mode, rt) for mode in ("balance-cached", "balance-held")
                                        for rt in ("jit", "aot")})
        for i in range(0, 288, 48):
            self.assertEqual([k[1:] for k in ORDER[i:i+24]], [k[1:] for k in ORDER[i+24:i+48][::-1]])
        for cell in CASES:
            for parity in (0, 1):
                arms = [a for b, m, rt, v, a in ORDER if b % 2 == parity and (m, rt) == cell and v == "baseline"]
                self.assertEqual(Counter(zip(*[iter(arms)] * 3)), dict.fromkeys(permutations(ARMS), 1))

    def test_observations(self):
        zeros = ",".join(["0"] * 2048)
        def record(k):
            _, mode, rt, version, arm = k
            edit = version == "candidate" and arm == "give"
            ns = 10 * (1 + ARMS.index(arm)) - 10 * edit
            output = "\n".join([header(rt), expected(mode)[0], "1000000000|1000000|500",
                        *([f"{ns * 8192}|29|7|{(4 - edit)*8192}"] * 16), zeros, zeros, run.sha(IDS)])
            return dict(key=list(k), output=output, error="", code=0)
        rows = [record(k) for k in ORDER]
        for cell in summarize(rows):
            self.assertAlmostEqual(cell["builds"]["give"]["ratio"]["median"], 2/3)
            self.assertEqual(cell["builds"]["give"]["bytes"]["median"], -1)
            self.assertTrue(cell["builds"]["give"]["ratio"]["flag"])
            self.assertAlmostEqual(cell["residuals"]["give-matched"]["candidate"]["ratio"]["median"], 1)
        with self.assertRaises(ValueError):
            summarize(rows[1:])
        rows[-1]["output"] = rows[-1]["output"].replace(expected(ORDER[-1][1])[0], "bad")
        with self.assertRaises(ValueError):
            summarize(rows)


if __name__ == "__main__":
    unittest.main()
