"""Deterministic controls for the history gate. Never benchmark in CI."""
from copy import deepcopy
from pathlib import Path
import statistics
from tempfile import TemporaryDirectory
import unittest

import history as h
import report


def fixture(samples, eligible=True, case="a"):
    pin = h.sha(b"test")
    host, work, overlay = {"arch": "test"}, {"rows": 42}, {"series.py": pin}
    row = dict(id=f"test/{case}/give/1/process/ms", family="test", case=case, variant="give",
               boundary="process", workers=1, unit="ms", samples=samples, n=len(samples),
               min=min(samples), max=max(samples), median=statistics.median(samples),
               cv=statistics.stdev(samples) / statistics.mean(samples) if any(samples) else 0,
               variable=False, comparable=eligible, label="comparable" if eligible else "descriptive",
               reason="fixture", evidence="tmp/run", input_sha256=pin, work=work,
               work_sha256=h.sha(h.canonical(work)))
    row["variable"] = row["cv"] > .1 or row["max"] - row["min"] > row["median"] * .25
    return dict(schema="give.survey.v1", revision="abcd123", source_revision="abcd123"+"0"*33,
                source_sha256=pin, host=host, host_sha256=h.sha(h.canonical(host)), overlay=overlay,
                survey_sha256=h.sha(h.canonical(overlay)), evidence_sha256={"tmp/run": pin}, metrics=[row])


class History(unittest.TestCase):
    def setUp(self):
        self.base = fixture([100]*5)

    def status(self, head, base=None):
        return h.compare(base or self.base, head)["rows"][0]["status"]

    def test_threshold(self):
        self.assertEqual(self.status(fixture([110]*5)), "possible_regression")
        self.assertEqual(self.status(fixture([88]*5)), "possible_improvement")
        self.assertEqual(self.status(fixture([109]*5)), "within_threshold")
        self.assertEqual(self.status(fixture([90]*5, False)), "descriptive")
        self.assertEqual(self.status(fixture([90]*5), fixture([0]*5)), "rerun")
        self.assertEqual(self.status(fixture([100, 110, 111, 111, 112])), "rerun")
        self.assertEqual(self.status(fixture([90, 90, 90, 90, 160])), "rerun")

    def test_identity(self):
        for key, digest in [("host", "host_sha256"), ("overlay", "survey_sha256"), ("work", "work_sha256")]:
            head = fixture([112]*5)
            parent = head if key != "work" else head["metrics"][0]
            parent[key]["different"] = h.sha(b"other")
            parent[digest] = h.sha(h.canonical(parent[key]))
            self.assertEqual(self.status(head), "incompatible")
        head = fixture([111]*5)
        head["metrics"][0]["input_sha256"] = h.sha(b"other")
        self.assertEqual(self.status(head), "incompatible")
        self.assertEqual(h.compare(self.base, fixture([111]*5, case="b"))["summary"], {"added":1, "missing":1})

    def test_forgery(self):
        for key, value in dict(n=4, median=111, samples=[True]*5, variable=True, work={"rows":41},
                               cv=1, workers=2, comparable=False, evidence="tmp/wrong").items():
            head = deepcopy(self.base)
            head["metrics"][0][key] = value
            self.assertRaises(ValueError, h.compare, self.base, head)
        self.base["metrics"] *= 2
        self.assertRaises(ValueError, h.validate, self.base)

    def test_freeze(self):
        with TemporaryDirectory() as temp:
            root = Path(temp)
            for f in ["tmp/run", "Benchmarks/Survey/series.py"]:
                (root/f).parent.mkdir(parents=True)
                (root/f).write_bytes(b"test")
            out = root/"snapshot.json"
            h.freeze(self.base, root, out)
            self.assertEqual(h.read(out), self.base)
            self.assertRaises(FileExistsError, h.freeze, self.base, root, out)
            out.write_text(out.read_text().replace("abcd123", "abcd124"))
            self.assertRaises(ValueError, h.read, out)
            (root/"tmp/run").write_text("changed")
            self.assertRaises(ValueError, h.freeze, self.base, root, root/"bad.json")
            out.write_text('{"schema":1,"schema":2}')
            self.assertRaises(ValueError, h.read, out)

    def test_offline_report(self):
        self.base["metrics"][0]["reason"] = "</script><i>untrusted description</i>"
        html = report.render(self.base)
        self.assertNotIn("<i>untrusted", html)
        self.assertNotIn("__SERIES__", html)

    def test_public_archived_samples(self):
        doc = h.read(Path(__file__).parent/"baselines"/"23d51f5-public.json")
        self.assertEqual(h.sha(h.canonical(doc)), "bd10178cc899874d424f93aff974cbfc21dbfa5fddb261ba3c0e15dbcaa14fdf")
        families = {m["family"] for m in doc["metrics"]}
        self.assertNotIn("taskbench", families)
        self.assertEqual(len(families), 26)
        self.assertEqual(len(doc["metrics"]), 585)
        self.assertEqual(set(doc["evidence_sha256"]), {m["evidence"] for m in doc["metrics"]})
        self.assertNotIn("tmp/survey/tasks.out", doc["evidence_sha256"])
        self.assertEqual(sum(m["comparable"] for m in doc["metrics"]), 426)
        self.assertEqual(sum(m["comparable"] and not m["variable"] for m in doc["metrics"]), 397)


if __name__ == "__main__":
    unittest.main()
