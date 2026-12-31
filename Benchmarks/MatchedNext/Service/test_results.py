import copy
import unittest

import results
import run
import service


class Checks(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.old, cls.new = results.archived()
        cls.inputs = {c: service.oracle(c) for c in service.cases()}

    def test_replay(self):
        old, new, delta = results.compare(self.old, self.new)
        self.assertEqual(4, len(delta["rows"]))
        self.assertFalse(delta["eligible"])
        for item in (old, new):
            self.assertEqual((36, 16), (item["checked_launches"], item["timed_launches"]))
            checks = {c["case"]: c["work"] for c in item["checks"]}
            for name, expected in [("rare", 128), ("dense", 1920), ("denied", 4), ("suspended", 5)]:
                self.assertEqual(expected, checks[name]["reads"])
                self.assertEqual(expected, checks[name]["commits"])
            for name in ("gate", "read", "zero", "publish"):
                self.assertEqual(2, checks[name]["commits"])
            self.assertEqual(0, checks["cancel"]["authorizations"])

    def test_tampered_gate(self):
        raw = copy.deepcopy(self.old)
        first = raw["check"][0]
        first["stdout"] = first["stdout"].replace("g0", "g1", 1)
        with self.assertRaisesRegex(ValueError, "trace"):
            results.summarize(raw, self.inputs)

    def test_different_protocol(self):
        raw = copy.deepcopy(self.old)
        raw["pins"]["harness"]["Protocol.md"] = "bad"
        with self.assertRaisesRegex(ValueError, "harness"):
            results.compare(raw, self.new)


if __name__ == "__main__":
    unittest.main()
