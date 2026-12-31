"""Synthetic rows only. These tests never run binaries or reserve a measurement slot."""
import unittest

from series import SCHEDULE, guard, observe, summarize, target


def fake(key):
    b, mode, rt, build, arm = key
    t = target(mode, rt)
    elapsed = 8192
    if build == "join03":
        elapsed += {"give": 1024, "matched": 640, "direct": -768 if b % 2 else 768}[arm]
    vector = lambda n: ",".join([str(n)] * 2048)
    pending = vector(9) if "held" in mode else "none"
    batch = f"{elapsed}|1|2|8192"
    lines = [*t[:2], "1000000000|1000000|4096", *([batch] * 16), vector(18), vector(0), pending, t[-1]]
    return dict(key=list(key), code=0, output="\n".join(lines) + "\n", error="", utc="2000-01-01T00:00:00+00:00")


class Replay(unittest.TestCase):
    def test_full_order(self):
        data = summarize(map(fake, SCHEDULE))
        self.assertEqual(len(data), 12)
        for name, row in data.items():
            self.assertTrue(row["control_drift"])
            self.assertTrue(row["builds"]["give"]["ratio"]["flag"])
            self.assertTrue(row["builds"]["direct"]["ratio"]["orderSplit"])
            self.assertTrue(row["builds"]["direct"]["ratio"]["possibleSlowdown"])
            self.assertFalse(row["builds"]["direct"]["ratio"]["flag"])
            self.assertNotIn("cpuRatio", row["builds"]["give"])
            self.assertEqual(row["builds"]["give"]["ratio"]["median"], 1.125)
            arm = row["absolute"]["join03/give"]
            self.assertEqual(arm["managed_bytes"]["median"], 1)
            self.assertEqual(arm["elapsed_ns"]["median"], 18)
            self.assertEqual(arm["elapsed_limited"], list(range(1, 13)))
            if "held" in name:
                self.assertEqual(arm["pending_ns"]["median"], 9)
            else:
                self.assertNotIn("pending_ns", arm)

    def test_refusals(self):
        key = next(k for k in SCHEDULE if k[1] == "both-held")
        row = fake(key)
        for change in (dict(key=list(SCHEDULE[-1])), dict(code=1), dict(error="unexpected")):
            with self.assertRaises(ValueError):
                observe({**row, **change}, key)
        for i, bad in [(0, "10.0.16|False|2"), (1, "wrong work"), (3, "1|1|2|-1"),
                       (19, "0"), (20, "-1"), (21, "none"), (22, "missing pin")]:
            lines = row["output"].splitlines()
            lines[i] = bad
            with self.assertRaises(ValueError):
                observe({**row, "output": "\n".join(lines)}, key)
        with self.assertRaises(ValueError):
            summarize([])


if __name__ == "__main__":
    guard()
    unittest.main()
