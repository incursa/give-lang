"""No-clock scheduling and replay tests using archived observations only."""
from copy import deepcopy
import unittest

from paired import BUNDLE, SHA, inputs, match, report, results, schedule


class Replay(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.raw = report.read_bundle(BUNDLE, SHA)

    def test_schedule(self):
        self.assertEqual(list(schedule(False)), [("baseline", x) for x in ("check", "A", "B")])
        self.assertEqual(list(schedule(True)), [
            ("baseline", "check"), ("candidate", "check"),
            ("baseline", "A"), ("candidate", "A"), ("candidate", "B"), ("baseline", "B")])

    def test_changed_reference(self):
        pins = deepcopy(self.raw["pins"])
        pins["harness"]["Driver.cs"] = "changed"
        with self.assertRaises(ValueError):
            match(pins, self.raw)

    def test_missing_or_failed_launch(self):
        for phase in ("A", "B", "check"):
            raw = deepcopy(self.raw)
            raw[phase][0]["failure"] = "failed"
            with self.assertRaises(ValueError):
                results.summarize(raw, inputs())
            raw[phase].pop(0)
            with self.assertRaises(ValueError):
                results.summarize(raw, inputs())

    def test_altered_trace(self):
        raw = deepcopy(self.raw)
        text = raw["check"][0]["stdout"].splitlines()
        text[2] += ",O1"
        raw["check"][0]["stdout"] = "\n".join(text) + "\n"
        with self.assertRaises(ValueError):
            results.summarize(raw, inputs())

    def test_same_revision(self):
        with self.assertRaises(ValueError):
            results.compare(self.raw, self.raw)


if __name__ == "__main__":
    unittest.main()
