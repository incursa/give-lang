"""Archive and rejection checks. No deployment, clock or lock access."""
import unittest
from unittest.mock import patch

import slot30 as slot
from cold30 import a, guard, replay


class Admission(unittest.TestCase):
    def test_integrated_replay(self):
        with patch.object(a.plan, "verify_sources", side_effect=AssertionError("historic checkout")), \
             patch.object(a.old, "launch", side_effect=AssertionError("deployment")), \
             patch.object(a, "files", side_effect=AssertionError("private lab")):
            data = replay()
            self.assertEqual(148, sum(map(len, data["checks"].values())))
            self.assertEqual(288, len(slot.ORDER))
            self.assertEqual(set(x[1] for x in slot.ORDER), {"asset-held", "both-held"})
            self.assertEqual(data["schedule"], [list(key) for key in slot.ORDER])
            record = slot.inputs()
            slot.validate(record, a.sha(a.encode(record)))

    def test_reject_bad_control_or_caller(self):
        data = replay()
        group = data["checks"]["async03/aot"]
        for index in (0, 1, 2, 35, 36):
            old = group[index]["output"]
            group[index]["output"] = old + "extra\n"
            with self.assertRaises(ValueError):
                a.validate(data)
            group[index]["output"] = old
        data["files"]["linker"]["base36"]["caller"] = "wrong"
        with self.assertRaises(ValueError):
            a.validate(data)

    def test_reject_wrong_build_and_schedule(self):
        data = replay()
        data["files"]["deployment"]["async03"]["jit"]["Monad.Runtime.dll"] = a.RUNTIME["base36"]
        with self.assertRaises(ValueError):
            a.validate(data)
        data = replay()
        data["schedule"].reverse()
        with self.assertRaises(ValueError):
            a.validate(data)


if __name__ == "__main__":
    guard()
    unittest.main()
