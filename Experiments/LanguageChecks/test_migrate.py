# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise the migration report through the Release compiler and command line."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

import migrate


class MigrationTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix="Give migration checks ")
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)

    def make(self, name, source, profile="records", version=1):
        path = self.root / (name + ".gv")
        path.write_bytes(source if isinstance(source, bytes) else source.encode())
        self.manifest(path).write_text(json.dumps({"schema": f"give.project.v{version}",
                                                   "profile": profile, "source": path.name}), encoding="utf8")
        return path

    @staticmethod
    def manifest(path):
        return path.with_suffix(".gv.json")

    def report(self, rc, *files):
        before = {p.name: p.read_bytes() for p in self.root.iterdir() if p.is_file()}
        result = subprocess.run([sys.executable, "-B", Path(migrate.__file__).resolve(), *files],
                                cwd=self.root, capture_output=True, timeout=60)
        self.assertEqual(result.returncode, rc, (result.stderr, result.stdout))
        self.assertEqual(before, {p.name: p.read_bytes() for p in self.root.iterdir() if p.is_file()})
        report = json.loads(result.stdout)
        self.assertEqual(report["schema"], "give.migration.v1")
        self.assertEqual(len(report["projects"]), len(files))
        return report["projects"]

    def test_exact(self):
        total = (migrate.ROOT / "examples/records/Total.gv").read_bytes()
        a = self.make("Example", b"\xef\xbb\xbf" + total, version=2)
        paths = [a, self.manifest(a)]
        for example in ["Telemetry", "Packets"]:
            data = (migrate.ROOT / f"examples/segments/{example}.gv").read_bytes()
            paths.append(self.make(example, data, "segments", 2))
        paths.append(self.make("Wrap", total.replace(b"Map(", b"WrappingMap("), version=2))
        rows = self.report(0, *paths)
        for row in rows:
            self.assertEqual(row["status"], "equivalent")
            self.assertEqual(row["legacy"]["sha256"], row["give"]["sha256"])
        self.assertEqual(rows[0]["sourceSha256"], hashlib.sha256(a.read_bytes()).hexdigest())
        self.assertEqual(rows[1]["legacy"], rows[0]["legacy"])
        self.assertEqual(rows[-1]["give"]["stageModes"], ["filter:checked-i32", "map:wrap-i32"])

    def test_wire_modes(self):
        log, jq, frames = [migrate.ROOT / f"Benchmarks/{p}.gv" for p in
                           ("LogScan/LogScan", "Jq/Case", "Discovery/Frames")]
        plain = self.make("Plain", "indexed main(bytes x){var s=Segments(x,2);"
                          "var v=SumBytes(s);return Indexed(v);}", "segments")
        rows = self.report(1, log, jq, self.manifest(frames), plain)
        for row in rows:
            self.assertEqual(row["status"], "changed")
        for row in rows[:2]:
            self.assertTrue(all(item.endswith("wrap-i32") for item in row["legacy"]["stageModes"]))
            self.assertTrue(all(item.endswith("checked-i32") for item in row["give"]["stageModes"]))
        self.assertEqual(rows[2]["legacy"]["stageModes"],
                         ["predicate:wrap-i32", "map:checked-i32", "filter:wrap-i32"])
        self.assertEqual(rows[2]["give"]["stageModes"],
                         ["predicate:checked-i32", "map:checked-i32", "filter:checked-i32"])
        self.assertEqual(rows[3]["legacy"]["stageModes"], [])
        self.assertEqual(rows[3]["give"]["stageModes"], [])
        self.assertEqual(rows[3]["reason"], "Plan bytes differ.")

    def test_effects_and_binding_are_insufficient(self):
        text = self.make("Label", "text main(text src){return Trim(src);}", "text")
        data = self.make("Data", "text main(text src){return ReadText(input.stream);}", "data")
        flow = self.make("Flow", "int main(){var n=read(input.x);var w=write(output.log,n);return w;}", "integer")
        rows = self.report(1, text, data, flow)
        for row in rows:
            self.assertEqual(row["status"], "unsupported")
            self.assertTrue(row["legacy"]["accepted"])
            self.assertNotIn("sha256", row["legacy"])
        self.assertIn("sha256", rows[0]["give"])
        for row in rows[1:]:
            self.assertFalse(row["give"]["accepted"])
            self.assertIn("effect", row["reason"])

    def test_failures_do_not_overwrite_or_stop_review(self):
        broken = self.make("Syntax", "long main(")
        changed = migrate.ROOT / "Benchmarks/Jq/Case.gv"
        missing = self.root / "Missing.gv"
        mismatched = self.make("Alias", "")
        raw = self.manifest(mismatched)
        raw.write_bytes(self.manifest(broken).read_bytes())
        rows = self.report(2, missing, mismatched, broken, changed)
        self.assertEqual([r["status"] for r in rows], ["error", "error", "invalid", "changed"])
        for data in [b"{" + raw.read_bytes()[1:-1] + b',"profile":"records"}',
                     raw.read_bytes().replace(b"Syntax.gv", b"../Other.gv"),
                     b" " * 16385, b"\xff", b"null"]:
            raw.write_bytes(data)
            with self.assertRaises(ValueError):
                migrate.load(raw)
        raw.write_bytes(self.manifest(broken).read_bytes())
        broken.unlink()
        broken.symlink_to(mismatched)
        with self.assertRaises(ValueError):
            migrate.load(raw)
        with self.assertRaises(ValueError):
            migrate.load(migrate.ROOT / "examples/records/Total.gv")

    def test_bytes_are_authoritative(self):
        file = self.make("Product", "")
        summary = {"accepted": True, "stageModes": [], "sha256": "same"}
        answers = [(b'{}', summary), (b'{}\n', summary)]
        with patch.object(migrate, "compile_plan", side_effect=answers):
            self.assertEqual(migrate.compare(file)["status"], "changed")


if __name__ == "__main__":
    unittest.main()
