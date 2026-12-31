"""Synthetic observations only. Verify paired contrasts, ordering and incomplete-data refusal."""
from collections import Counter
import unittest

from contrast import ARMS, CELLS, run, schedule, summarize
from controls import IDS, N, header, oracle


class Contrast(unittest.TestCase):
    def test_order(self):
        keys = list(schedule())
        self.assertEqual(len(keys), 144)
        self.assertEqual(len(set(keys)), 144)
        for cell in CELLS:
            arms = [k[-1] for k in keys if k[1:3] == cell]
            for i in range(3):
                self.assertEqual(Counter(arms[i::3]), dict.fromkeys(ARMS, 4))

    def test_differences(self):
        def row(key):
            block, mode, rt, _, arm = key
            ns = block + (1 + ARMS.index(arm)) * (3 if mode == "quote-ready" else 1)
            zeros = ",".join(["0"] * N)
            result = "\n".join([header(rt), work[mode], "1000000000|1000000|10",
                    *([f"{ns * N * 4}|1|0|512"] * 16), zeros, zeros, run.sha(IDS)])
            return dict(key=list(key), code=0, error="", output=result)
        work = {mode: oracle(mode)[0] for mode in set(m for m, _ in CELLS)}
        rows = list(map(row, schedule()))
        table = summarize(rows)
        for cell in table["cells"]:
            for pair in cell["contrasts"].values():
                self.assertNotIn("cpu_ns", pair)
        for marginal in table["marginal"].values():
            for key, value in zip((*ARMS, "matched-direct", "give-matched", "give-direct"), (1, 2, 3, 1, 1, 2)):
                self.assertAlmostEqual(marginal[key]["median"], value)
        with self.assertRaises(ValueError):
            summarize(rows[:-1])
        rows[0]["output"] = rows[0]["output"].replace("1000000000", "-1")
        with self.assertRaises(ValueError):
            summarize(rows)


if __name__ == "__main__":
    unittest.main()
