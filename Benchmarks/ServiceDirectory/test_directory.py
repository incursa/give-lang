"""Check order, arm coverage and the held frontier in the independent oracle."""
from collections import Counter
from itertools import permutations
import unittest

from campaign import ARMS, CASES, ORDER, expected


class DirectoryStudy(unittest.TestCase):
    def test_balance(self):
        self.assertEqual(len(ORDER), 288)
        self.assertEqual(len(set(ORDER)), 288)
        self.assertEqual(set(CASES), {(m,t) for m in ("directory-held", "directory-cached") for t in ("jit","aot")})
        for i in range(0, 288, 48):
            self.assertEqual([k[1:] for k in ORDER[i:i+24]], [k[1:] for k in ORDER[i+24:i+48][::-1]])
        for cell in CASES:
            for parity in (0, 1):
                arms = [a for b, m, rt, v, a in ORDER if b % 2 == parity and (m, rt) == cell and v == "baseline"]
                self.assertEqual(Counter(zip(*[iter(arms)] * 3)), dict.fromkeys(permutations(ARMS), 1))

    def test_chain(self):
        work, events = expected("directory-held")
        self.assertEqual(work.split("|")[:-1], ["2048"] * 5)
        self.assertTrue(events.startswith("A1,R1,a18,B18,b65,C65,c166,O166,"))
        self.assertEqual(events.count("R1,"), 2048)


if __name__ == "__main__":
    unittest.main()
