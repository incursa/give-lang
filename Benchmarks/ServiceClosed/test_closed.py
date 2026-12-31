"""No benchmark or executable launches. Verify synthetic raw rows and controls."""
import unittest

import campaign
from closed import IDS, N, ORDER, header, observe, oracle, run, summarize, verify_order


def record(key):
    _, mode, rt, arm = key
    ns = 10 if arm == "bound" else 20
    timestamps = ",".join(["0"] * N)
    lines = [header(rt), oracle(mode)[0], "1000000000|1000000|25",
             *([f"{ns*8192}|22|2|{ns*8192}"] * 16), timestamps, timestamps, run.sha(IDS)]
    return dict(key=list(key), output="\n".join(lines), code=0, error="")


class ClosedTest(unittest.TestCase):
    def test_arms(self):
        verify_order()
        evidence = campaign.checks()
        self.assertEqual(len(evidence["traces"]), 36)
        self.assertEqual(sum(map(len, evidence["controls"].values())), 486)
        for m in ("denied", "ready", "held"):
            work, trace, potential = oracle(m)
            self.assertEqual(potential, 0 if m == "denied" else 2048)
            self.assertEqual(work.split("|")[1], "0")
            self.assertNotIn("B", trace)
            self.assertNotIn("b", trace)
            self.assertEqual(trace.count("R1,"), 2048 if m == "held" else 0)
        self.assertTrue(oracle("held")[1].startswith("A1,R1,a1,C3001,c3008,O3008,"))

    def test_pairs(self):
        rows = [record(k) for k in ORDER]
        result = summarize(rows)
        self.assertEqual(len(result), 6)
        for cell in result:
            self.assertEqual(cell["pairs"]["bound/open"]["ratio"]["median"], .5)
            self.assertEqual(cell["pairs"]["bound/matched"]["bytes"]["median"], -10)
            self.assertFalse(cell["pairs"]["open/seq"]["ratio"]["flag"])
        with self.assertRaises(ValueError):
            summarize(rows[:-1])
        with self.assertRaises(ValueError):
            observe(rows[0], ORDER[1])

    def test_bad_work(self):
        key = ORDER[0]
        for line in (0, 1, 2, 3, 19, 20, 21):
            row = record(key)
            wire = row["output"].splitlines()
            wire[line] = "0"
            row["output"] = "\n".join(wire)
            with self.assertRaises(ValueError):
                observe(row, key)


if __name__ == "__main__":
    unittest.main()
