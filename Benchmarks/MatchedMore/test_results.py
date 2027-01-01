import copy
from pathlib import Path
import tempfile
import unittest

from capture import HERE, OUT, model, run
import results


class Frontiers(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.cases = {case.name: case for case in model.cases()}
        cls.inputs = {c: model.oracle(c) for c in cls.cases.values()}

    def observed(self, name):
        case = self.cases[name]
        return results.measured_work(case, self.inputs[case]), self.inputs[case][1]

    def test_held(self):
        work, events = self.observed("directory-held")
        self.assertEqual(work["released"], 2048)
        self.assertTrue(events.startswith("A1,R1,a18,B18,b65,C65,c166,O166,"))
        work, events = self.observed("balance-held")
        self.assertEqual(work["released"], 2048)
        self.assertTrue(events.startswith("A1,B1,b14,R1,a18,O32,"))

    def test_failure_order(self):
        for name, last in (("left-held-both", "A3,B3,!2,R1,!1"), ("right-held-both", "A3,!1,B3,R2,!2")):
            work, events = self.observed("balance-" + name)
            self.assertEqual(work["status"], "first+second")
            self.assertEqual(work["replies"], 2)
            self.assertTrue(events.endswith(last))
        for name, expected in (("first", (3, 2, 2)), ("second", (3, 3, 2)), ("third", (3, 3, 3))):
            work, _ = self.observed("directory-" + name)
            self.assertEqual(tuple(work[k] for k in ("first", "second", "third")), expected)

    def test_snapshot(self):
        import base64
        work, events = self.observed("labels-whitespace")
        self.assertEqual(base64.b64decode(events).decode(), "A\n雪")
        self.assertEqual(work["output_bytes"], 5)
        self.assertEqual(self.observed("labels-invalid")[0]["status"], "Invalid UTF-8 bytes.")
        self.assertEqual(self.observed("labels-oversize")[0]["status"], "Value exceeds 1048576 units.")

    def test_trace_mutation(self):
        if (HERE / "evidence/sha256.json").exists():
            rows = results.archived()[0]["check"]
        else:
            rows = run.read_rows(OUT / "b5eb9f9", "check")
        self.assertEqual(len(run.validate(rows, "check", self.inputs)), 96)
        rows[0]["stdout"] = rows[0]["stdout"].replace("A1,", "A2,", 1)
        with self.assertRaisesRegex(ValueError, "trace"):
            run.validate(rows, "check", self.inputs)


class Replay(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.captures = results.archived()
        cls.inputs = {case: model.oracle(case) for case in model.cases()}

    def test_all(self):
        for raw in self.captures:
            report = results.summarize(raw, self.inputs)
            self.assertEqual((96, 64), (report["checked_launches"], report["timed_launches"]))
            self.assertEqual(16, len(report["rows"]))
            self.assertFalse(report["eligible"])
            for row in report["rows"]:
                self.assertEqual(set(row["repeats"]), {"A", "B"})
                self.assertEqual(row["repeats"]["B"]["give"]["batches"], 9)
        analysis = results.diagnostics([results.summarize(raw, self.inputs) for raw in self.captures], HERE / "evidence")
        for rev in analysis["revisions"]:
            self.assertEqual(8, len(rev["contrasts"]))
            self.assertEqual(set(rev["lowering"]), {"Directory", "Balance", "Labels"})
        if len(self.captures) == 2:
            _, change = results.compare(*self.captures, self.inputs)
            self.assertEqual(len(change["rows"]), 16)
            self.assertFalse(change["eligible"])

    def test_tampering(self):
        for label in ("first", "sample", "allocation", "order", "missing", "exit", "host", "harness", "input"):
            raw = copy.deepcopy(self.captures[0])
            row = raw["A"][0]
            lines = row["stdout"].splitlines()
            if label == "first":
                lines[1] = "0|" + lines[1].split("|", 1)[1]
            elif label == "sample":
                lines.pop(7)
            elif label == "allocation":
                lines[7] = "1|-1|1"
            elif label == "order":
                raw["A"].reverse()
            elif label == "missing":
                raw["B"].pop()
            elif label == "exit":
                row["exit"] = 1
            elif label == "host":
                raw["pins"]["controls"]["DOTNET_PROCESSOR_COUNT"] = "2"
            elif label == "harness":
                raw["pins"]["harness"]["Driver.cs"] = "bad"
            elif label == "input":
                lines[-1] = "bad"
            row["stdout"] = "\n".join(lines) + "\n"
            with self.subTest(label=label), self.assertRaises(ValueError):
                results.summarize(raw, self.inputs)

    def test_bundle_digest(self):
        with tempfile.TemporaryDirectory() as root:
            path = Path(root) / "bad.gz"
            path.write_bytes(b"wrong")
            with self.assertRaisesRegex(ValueError, "digest"):
                results.read_bundle(path, "bad")


if __name__ == "__main__":
    unittest.main()
