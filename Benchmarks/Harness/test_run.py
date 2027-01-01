"""Black-box tests. Supply only generated inputs and execute real child processes."""
import hashlib
import json
from pathlib import Path
import statistics
import subprocess
import sys
import tempfile
import unittest


RUN = Path(__file__).resolve().with_name("run.py")


class Harness(unittest.TestCase):
    def setUp(self):
        Path("tmp").mkdir(exist_ok=True)
        tmp = tempfile.TemporaryDirectory(dir="tmp")
        self.addCleanup(tmp.cleanup)
        self.cwd = Path(tmp.name)

    def invoke(self, *flags, code="print(42)", status=0, track="A", name="report.json"):
        command = [sys.executable, str(RUN), "--name", "test", "--source", "generated",
                   "--variant", "python", "--input", "v1", "--track", track, "--out", name,
                   "--repeat", "2", "--warmup", "1", *flags, "--", sys.executable, "-c", code]
        result = subprocess.run(command, cwd=self.cwd, capture_output=True, text=True, timeout=15)
        self.assertEqual(result.returncode, status, result.stdout + result.stderr)
        if status == 2:
            return result.stderr
        doc = json.loads((self.cwd / name).read_bytes())
        seal = doc.pop("sha256")
        raw = json.dumps(doc, sort_keys=True, separators=(",", ":")).encode()
        self.assertEqual(hashlib.sha256(raw).hexdigest(), seal)
        self.assertEqual(doc["status"] == "ok", status == 0)
        return doc

    def test_process_and_counters(self):
        code = """import json, os
print(json.dumps(dict(result=42,workers=int(os.environ["RAYON_NUM_THREADS"]),
                      metrics={"tasks":12, "skipped":1})))
"""
        doc = self.invoke("--workers", "2", "--version-cmd", "python3 --version",
                          "--expect-json", '{"workers":2,"result":42}', "--metrics-key", "metrics",
                          "--units", "12", "--unit", "tasks", code=code)
        self.assertTrue(doc["protocol"]["environment"]["versions"][0]["output"])
        self.assertEqual([s["phase"] for s in doc["samples"]], ["warmup", "measure", "measure"])
        for s in doc["samples"]:
            self.assertTrue(s["correct"])
            self.assertEqual(s["counters"], {"tasks": 12, "skipped": 1})
            self.assertGreater(s["peak_rss_bytes"], 1024)
            self.assertGreater(s["cpu_s"], 0)
            self.assertEqual(s["wall_ns"] / 1e9, s["wall_s"])
            self.assertEqual(s["units_per_s"], 12 / s["wall_s"])
        times = [s["wall_s"] for s in doc["samples"][1:]]
        self.assertEqual(doc["summary"]["wall_s"]["median"], statistics.median(times))
        self.assertEqual(doc["summary"]["wall_s"]["p95"], max(times))

    def test_fail_closed(self):
        for code, flags in [
            ("print(41)", ["--expect-text", "42"]),
            ("print(42); exit(3)", ["--expect-text", "42"]),
            ("import time; time.sleep(2)", ["--expect-text", "42", "--timeout", "0.05"]),
            ('print(42)', ["--expect-sha256", hashlib.sha256(b"42").hexdigest()]),
            *[(f"print({bad!r})", ["--expect-json", '{"n":1}'])
              for bad in ['{}', '{"n":true}', '{"n":1,"n":1}', '{"n":1,"m":NaN}']],
            ("""print('{"n":1,"m":{"x":false}}')""", ["--expect-json", '{"n":1}',
                                                       "--metrics-key", "m"]),
        ]:
            with self.subTest(code=code):
                doc = self.invoke(*flags, code=code, status=1)
                self.assertEqual(len(doc["samples"]), 1)
                self.assertFalse(doc["samples"][0]["correct"])
                self.assertNotIn("summary", doc)

    def test_generated_output_must_change(self):
        flags = ["--expect-file", "answer", "--expect-sha256", hashlib.sha256(b"42").hexdigest()]
        code = 'from pathlib import Path; Path("answer").write_bytes(b"42")'
        self.invoke(*flags, code=code, track="B")
        doc = self.invoke(*flags, status=1, track="B")
        self.assertIn("stale", doc["error"])

    def test_warmup_success_does_not_hide_failure(self):
        code = """from pathlib import Path
p = Path("seen")
print(41 if p.exists() else 42)
p.touch()"""
        doc = self.invoke("--expect-text", "42", code=code, status=1)
        self.assertEqual([s["correct"] for s in doc["samples"]], [True, False])
        self.assertNotIn("summary", doc)

    def test_input_mutation(self):
        (self.cwd / "data").write_text("v1")
        code = 'from pathlib import Path; Path("data").write_text("v2"); print(42)'
        doc = self.invoke("--expect-text", "42", "--input-file", "data", code=code, status=1)
        self.assertIn("changed", doc["error"])
        self.assertNotIn("summary", doc)

    def test_regression_and_tamper_controls(self):
        code = 'import runpy; runpy.run_path("child.py")'
        child = self.cwd / "child.py"
        child.write_text("print(42)")
        flags = ["--expect-text", "42", "--artifact", "child.py"]
        self.invoke(*flags, name="ref.json", code=code)
        ref = self.cwd / "ref.json"
        pin = hashlib.sha256(ref.read_bytes()).hexdigest()
        flags += ["--baseline", "ref.json"]
        self.invoke(*flags, "--baseline-sha256", pin, "--max-regression-pct", "10000", code=code)
        child.write_text("import time; time.sleep(0.25); print(42)")
        report = self.invoke(*flags, code=code, status=1)
        self.assertEqual(report["status"], "regression")
        self.assertGreater(report["baseline"]["change_pct"], 10)
        self.assertIn("track", self.invoke(*flags, code=code, track="B", status=2))
        self.assertIn("workers", self.invoke(*flags, "--workers", "2", code=code, status=2))
        doc = json.loads(ref.read_text())
        doc["summary"]["wall_s"]["median"] = 1
        ref.write_text(json.dumps(doc))
        self.assertIn("digest mismatch", self.invoke(*flags, code=code, status=2))
        doc.pop("sha256")
        raw = json.dumps(doc, sort_keys=True, separators=(",", ":")).encode()
        doc["sha256"] = hashlib.sha256(raw).hexdigest()
        ref.write_text(json.dumps(doc))
        self.assertIn("invalid baseline summary", self.invoke(*flags, code=code, status=2))
        self.assertIn("file digest mismatch", self.invoke(*flags, "--baseline-sha256", pin,
                                                        code=code, status=2))


if __name__ == "__main__":
    unittest.main()
