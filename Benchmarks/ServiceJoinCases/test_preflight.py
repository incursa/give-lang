import unittest
from collections import Counter
from itertools import product

from preflight import ARMS, BUILDS, CASES, encode, expected, guard, schedule, sha, verify


class ColdChecks(unittest.TestCase):
    def test_order(self):
        order = list(schedule())
        self.assertEqual(sha(encode(order)), "e6c6578c107696d4b0369d4b09182168804da96069710156c0122929a41d03f0")
        self.assertEqual(Counter(order), Counter(product(range(1, 13), CASES, ("jit", "aot"), BUILDS, ARMS)))
        for i in range(0, 864, 144):
            self.assertEqual([x[1:] for x in order[i:i+72]], [x[1:] for x in reversed(order[i+72:i+144])])
        positions = Counter((x[-1], i % 3) for i, x in enumerate(order))
        self.assertEqual(set(positions.values()), {96})

    def test_equal_outputs_different_provider_work(self):
        for a, b in (("cached", "fresh"), ("asset-held", "asset-held-fresh")):
            x, y = expected(a), expected(b)
            self.assertEqual(x[:3], y[:3])
            self.assertNotEqual(x[3], y[3])
            with self.assertRaises(ValueError):
                verify(x, y, a)

    def test_frontier(self):
        target = expected("both-held")
        self.assertTrue(target[2].startswith("A1,B1,R1,a18,R2,b14,O32,"))
        for bad in ("A1,R1,a18,B1,R2,b14", "A1,B1,R2,b14,R1,a18", "A1,B1,R1,a18", "A1,B1,R1,a19,R2,b14"):
            changed = target.copy()
            changed[2] = changed[2].replace("A1,B1,R1,a18,R2,b14", bad, 1)
            with self.assertRaises(ValueError):
                verify(changed, target, "trace")
        with self.assertRaises(ValueError):
            verify(target[:-1], target, "missing pin")
        with self.assertRaises(ValueError):
            verify(["PASS give/False/fail-left 2 ok"], ["PASS give/False/fail-left 2 IOException"], "fault")


if __name__ == "__main__":
    guard()
    unittest.main()
