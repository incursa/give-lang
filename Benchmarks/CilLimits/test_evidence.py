"""Replay the signed boundary study and reject altered observations."""
import contextlib
from copy import deepcopy
import gzip
from hashlib import sha256
import io
import json
import unittest

import run


class Evidence(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        bundle = (run.HERE / "evidence.json.gz").read_bytes()
        raw = gzip.decompress(bundle)
        run.require(sha256(bundle).hexdigest() == "d5c72a3eaf791b17334549eae11baaf916f92f5dff32008d024d5b71d7ef0a23"
                    and sha256(raw).hexdigest() == "f8ef1973aba7785b2e2821bb2767bf333e494d4476fa8ff21cde27b9134e7950",
                    "Unexpected boundary evidence")
        cls.data = json.loads(raw)

    def test_replay(self):
        self.assertEqual(self.data["after"]["revision"], "324ab827b2affbd22e13cbdd081b362c1d2faa2a")
        self.assertEqual(self.data["driver"]["run.py"], run.digest(run.HERE / "run.py"))
        with contextlib.redirect_stdout(io.StringIO()) as result:
            run.verify(self.data)
        self.assertIn("PASS 16 functions, 24 processes", result.getvalue())
        self.assertTrue(all(row[-1] == 0 for p in self.data["runs"] for row in p["batches"] if row[0] >= 0))

    def test_work_and_identity(self):
        for keys, value, message in [
            (("pairs",), 65535, "Different work"),
            (("after", "plan"), "a" * 64, "Different plan"),
            (("after", "hostFiles", "Probe.dll"), "b" * 64, "Different hostFiles"),
            (("before", "api"), "c" * 64, "Different api"),
            (("before", "runtime"), "d" * 64, "Different runtime"),
            (("after", "revision"), run.BASE, "Wrong baseline"),
            (("after", "cpu", "Count8"), {}, "Different cpu"),
            (("runs", 7, "host", "processors"), 2, "Changed architecture"),
            (("runs", 9, "host", "version"), "0.0.0", "Changed architecture"),
            (("runs", 0, "blackframe", "rejectedZero"), 0, "Missing BlackFrame"),
            (("runs", 1, "checked", "Detect"), 65536, "Missing output"),
            (("runs", 1, "shape", "Count8", "getters"), 1, "Wrong body"),
            (("after", "cil", "Count8", "reason"), "compact-expression", "Wrong BlackFrame"),
            (("runs", 1, "shape", "Cross", "helpers"), 0, "Wrong body"),
            (("runs", 1, "batches", 3, 3), 0, "Invalid timing"),
            (("runs", 1, "batches", 7, 5), -1, "Invalid timing"),
            (("runs", 1, "batches", 0, 2), -1, "Inconsistent outputs"),
            (("runs", 1, "batches", 0, 0), 0, "Different batch count"),
            (("runs", 5, "arm"), "after", "reordered processes"),
        ]:
            with self.subTest(keys=keys):
                data = deepcopy(self.data)
                target = data
                for part in keys[:-1]:
                    target = target[part]
                target[keys[-1]] = value
                with self.assertRaisesRegex(ValueError, message):
                    run.verify(data)


if __name__ == "__main__":
    unittest.main()
