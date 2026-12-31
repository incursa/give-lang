"""Parser and scheduling checks only. Never start service executables."""
from collections import Counter
import unittest

import study as s


class Study(unittest.TestCase):
    def test_schedule(self):
        order = list(s.schedule())
        self.assertEqual(len(order), 672)
        self.assertEqual(len(set(order)), 672)
        for i in range(0, len(order), 112):
            self.assertEqual([k[1:] for k in order[i:i+56]], [k[1:] for k in order[i+56:i+112][::-1]])
        self.assertEqual(Counter(k[-1] for k in order[::2]), {"give": 168, "cs": 168})

    def test_replay(self):
        def row(key):
            arr = ",".join(["123"] * s.N)
            output = "\n".join([s.header(key[2]), s.expected(key[1])[0], "1000000000|1000000|500",
                                *(["81000|51|27|4096"] * 16), arr, arr, s.run.sha(s.IDS)])
            return dict(key=list(key), code=0, output=output, error="")

        rows = list(map(row, s.schedule()))
        cells = s.summarize(rows)
        self.assertEqual(len(cells), 14)
        for cell in cells:
            for arm in cell["arms"].values():
                self.assertTrue(arm["clock_limited"])
                self.assertFalse(arm["cpu_limited"])
                self.assertEqual(arm["managed_bytes"][1], .5)
            for pair in cell["ratios"].values():
                for ratio in pair.values():
                    self.assertEqual(ratio["ratios"], [1.] * 12)
        key = next(s.schedule())
        first = rows[0]
        for old, new in (("81000", "-1"), ("|51|", "|-2|"), (s.run.sha(s.IDS), "bad"),
                         ("10.0.16", "10.0.15"), (s.expected(key[1])[0], "0")):
            with self.assertRaises(ValueError):
                s.observe(dict(first, output=first["output"].replace(old, new, 1)), key)
        limited = s.observe(dict(first, output=first["output"].replace("|51|27|", "|1|0|")), key)
        self.assertNotIn("cpu_ns", s.compare([limited] * 12, [limited] * 12))
        with self.assertRaises(ValueError):
            s.summarize(rows[1:])


if __name__ == "__main__":
    unittest.main()
