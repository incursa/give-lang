"""Small adversarial controls for the inspection census."""
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

import audit


def step(i, inputs=(), previous=None, predecessors=(), guards=(), after=()):
    return dict(activity=dict(id=i, inputs=inputs, guards=guards, after=after),
                previous=previous, predecessors=predecessors)


class Audit(unittest.TestCase):
    def test_demands(self):
        # Slot 8 is an independent completion root. Slot 9 consumes the result
        # but can never be demanded. Repeated operands count twice for size.
        plan = dict(steps=[step(i) for i in range(1, 7)] + [
            step(7, [1, 1], 2, [3, 4], [-5], [6]), step(8), step(9, [7])],
            roots=[7, 8], result=7)
        cil = dict(slots=9, unreachable=[9], expandedOccurrences="3")
        audit.check_model(plan, cil)
        for i in range(1, 10):
            with self.subTest(i=i), self.assertRaises(ValueError):
                audit.check_model(plan, cil | dict(unreachable=[i, 9] if i < 9 else []))
        with self.assertRaises(ValueError):
            audit.check_model(plan, cil | dict(expandedOccurrences="2"))

    def test_large_count(self):
        plan = dict(steps=[step(1)] + [step(i, [i-1, i-1]) for i in range(2, 257)], roots=[256], result=256)
        audit.check_model(plan, dict(slots=256, unreachable=[], expandedOccurrences=str(2**256-1)))

    def test_changes(self):
        row = dict(project="App", name="Test", planSha256="pin", cil={"reason": "compact-expression"})
        def doc(*rows):
            return dict(schema="give.lowering-audit.v1", exports=rows)
        self.assertEqual(audit.changes(doc(row), doc(row)), [])
        self.assertTrue(audit.changes(doc(row), doc(row | dict(cil={"reason": "straight-line"})))[0]["sameProjectPlan"])
        self.assertFalse(audit.changes(doc(row), doc(row | dict(planSha256="other")))[0]["sameProjectPlan"])
        self.assertEqual(len(audit.changes(doc(row), doc(row | dict(project="Other")))), 2)
        with self.assertRaises(ValueError):
            audit.changes(doc(row, row), doc(row))

    def test_empty_project(self):
        with TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "Benchmarks").mkdir()
            (root / "Benchmarks/Empty.msproj.json").write_text('{"exports":[]}')
            (root / "Benchmarks/Main.msproj.json").write_text('{"exports":["A"]}')
            with self.assertRaisesRegex(ValueError, "orphaned"):
                audit.inventory(root, root / "unused")


if __name__ == "__main__":
    unittest.main()
