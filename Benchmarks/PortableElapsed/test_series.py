"""Synthetic only. No service calls or clock access."""
from collections import Counter
from itertools import product
import json
import unittest

from series import BUILDS, CELLS, ORDER, answer, encode, guard, observe, sha, summarize


def fake(key):
    b, route, n, mode, build = key
    ticks = 2000
    if build == "phase29":
        ticks += {"Growth.Newest": -600, "Reuse.Run": 400, "Shared.Newest": 600 if b % 2 else -600,
                  "Growth.Size": 0}[route]
    steady = [ticks] * 9
    if route == "Growth.Size" and b == 7:
        steady[-1] *= 2
    counters = dict(Frequency=10**9, IsHighResolution=True, first=12345, warm=[1, 2, 3],
                    steady=steady, deltas=[0, 41, 42, 0] * 128)
    return dict(key=list(key), utc="2000-01-01T00:00:00+00:00", code=0, error="",
                output=(encode(counters) + encode(answer(key))).decode())


class Tests(unittest.TestCase):
    def test_schedule(self):
        self.assertEqual(len(ORDER), 384)
        self.assertEqual(sha(encode(ORDER)), "d08a3e36e57672408e3dd7d9e8daa7bd708e3ec598252d63e92134ab1b08e149")
        self.assertEqual(Counter(ORDER), Counter((b, *c, t) for b, c, t in product(range(1, 13), CELLS, BUILDS)))
        for i in range(0, 384, 64):
            self.assertEqual([k[1:] for k in ORDER[i:i+32]], [k[1:] for k in reversed(ORDER[i+32:i+64])])

    def test_raw(self):
        data = summarize(map(fake, ORDER))
        self.assertEqual(len(data), 16)
        for route, n, mode in CELLS:
            rec = data[f"{route}/{n}/{mode}"]
            self.assertEqual(rec["series"]["stage27"]["median"], 250 if n == 17 else 2000)
            launch = rec["series"]["stage27"]["launches"][0]
            self.assertEqual(launch["sampled_quantum_ns"], 41)
            self.assertEqual(launch["first_ns"], 12345)
            self.assertEqual(launch["zeros"], 256)
            if route == "Growth.Newest":
                self.assertEqual(rec["ratio"]["median"], .7)
            if route == "Reuse.Run":
                self.assertEqual(rec["status"], "investigate")
            if route == "Shared.Newest":
                self.assertTrue(rec["ratio"]["order_split"])
                self.assertEqual(rec["status"], "rerun")
            if route == "Growth.Size":
                self.assertEqual(rec["series"]["stage27"]["batch_noise"], [7])
                self.assertEqual(rec["status"], "rerun")

    def test_reject(self):
        k = ORDER[0]
        row = fake(k)
        counters, work = map(json.loads, row["output"].splitlines())
        for change in (dict(steady=[0] * 9), dict(warm=[2]), dict(first=-1), dict(deltas=[0] * 512),
                       dict(Frequency=0), dict(IsHighResolution=False)):
            with self.assertRaises(ValueError):
                output = (encode({**counters, **change}) + encode(work)).decode()
                observe({**row, "output": output}, k)
        for change in (dict(calls=0), dict(expected=0), dict(plan="changed"), dict(jit=False), dict(processors=2)):
            with self.assertRaises(ValueError):
                output = (encode(counters) + encode({**work, **change})).decode()
                observe({**row, "output": output}, k)
        with self.assertRaises(ValueError):
            observe(row, ORDER[1])
        with self.assertRaises(ValueError):
            summarize([])


if __name__ == "__main__":
    guard()
    unittest.main()
