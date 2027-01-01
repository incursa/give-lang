"""Rendering controls. Synthetic data stays in memory."""
import unittest

import build


class View(unittest.TestCase):
    def test_divided_runs(self):
        cell = build.cell(dict(target="jit", validated=True, passed=True, disagreement=True,
                               ratio=1.1, runs={"A": {"ratio": 1}, "B": {"ratio": 1.2}}, variable=True))
        self.assertIn('class="Split"', cell)
        self.assertIn("1.000× / 1.200×", cell)
        self.assertIn(" ~", cell)

    def test_unmeasured(self):
        rows = [dict(family=f, target=t, validated=False, excluded=["<unmeasured>"])
                for f in build.report.FAMILIES for t in build.report.TARGETS]
        html = build.matrix(dict(families=rows))
        self.assertEqual(html.count("&lt;unmeasured&gt;"), 20)
        self.assertEqual(html.count("5 missing"), 4)
        self.assertNotIn("href=", html)
        self.assertNotIn('class="Met"', html)


if __name__ == "__main__":
    unittest.main()
