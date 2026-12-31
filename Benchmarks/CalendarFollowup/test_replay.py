"""Check the published tables independently against integer ticks."""
import json
from statistics import median
import unittest

import replay as r


class CalendarArchive(unittest.TestCase):
    def test_report(self):
        raw = r.read()
        result = r.summarize(raw)
        self.assertEqual(result, json.loads((r.HERE / "slot29-summary.json").read_bytes()))
        self.assertEqual([(x["block"], x["role"]) for x in result["flagged"]],
                         [(4, "baseline"), (7, "native")])
        ticks = {}
        for i in range(8):
            for j in range(8):
                row = raw["capture"][f"{i}-{j}.json"]
                observed = [int(line.split(",")[1]) for line in row["stdout"].splitlines()[-9:]]
                ticks[i, row["role"], row["case"]] = sorted(observed)[4]
        lines = [line for line in (r.HERE / "Results.md").read_text().splitlines() if line.startswith("| ")]
        names = {"Baseline": "baseline", "Candidate": "candidate", "baseline": "baseline",
                 "C": "native", "C# AOT": "cs-aot"}
        seen = set()
        for line in lines:
            title, case, *values = map(str.strip, line.strip("|").split("|"))
            if title in ("Valid", "Mixed"):
                for arm, cell in zip(("baseline", "candidate", "cs-aot", "native"), [case, *values], strict=True):
                    ns = median(ticks[i, arm, title.lower()] for i in range(8)) / 2097152
                    self.assertEqual(cell, f"{ns:.3f}")
                seen.add(title)
            if not title.startswith(("Baseline / ", "Candidate / ")):
                continue
            a, b = [names[k] for k in title.split(" / ")]
            cases = ("valid", "mixed") if case == "Family" else (case.lower(),)
            reps = [median(median(ticks[i, a, c] / ticks[i, b, c] for i in (k, k+1)) for c in cases)
                    for k in range(0, 8, 2)]
            self.assertEqual(values, [f"{n:.5f}" for n in reps + [median(reps)]])
            seen.add((a, b, case))
        self.assertEqual(len(seen), 17)

    def test_reject_changes(self):
        for key, value in (("argv", []), ("stderr", "bad"), ("process_ns", 1)):
            raw = r.read()
            raw["capture"]["0-0.json"][key] = value
            with self.assertRaises(ValueError):
                r.summarize(raw)
        raw = r.read()
        row = raw["capture"]["0-0.json"]
        first = row["stdout"].splitlines()[1]
        row["stdout"] = row["stdout"].replace(first, first.rsplit(",", 1)[0] + ",0")
        with self.assertRaises(ValueError):
            r.summarize(raw)

    def test_thresholds(self):
        self.assertFalse(r.describe([1.25, 1.25, 1.25, 1.251], "native")["passed"])
        self.assertTrue(r.describe([2, 2.1, 2.2, 2], "native")["investigate"])
        self.assertTrue(r.describe([1.11, .9, 1.10, 1.11], "baseline")["recurring"])


if __name__ == "__main__":
    r.a.guard()
    unittest.main()
