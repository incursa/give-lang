"""Integration and negative tests. No deletion, mutation of inputs or arbitrary source paths."""
import json
import os
import tempfile
import unittest
from pathlib import Path

from build import WORK
from fixtures import generate
from oracle import check, digest, inspect
from run import command, invoke, probe_counts, stages


class ReferenceTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp(prefix="test-", dir=WORK)) / "tree"

    def cli(self, *extra):
        cmd = command(self.root, "B-sha256", 2)
        return invoke([*cmd[:-2], *extra, *cmd[-2:]])[0]

    def test_small_and_rejected_reports(self):
        generate(self.root, "small")
        with self.assertRaises(FileExistsError):
            generate(self.root, "small")
        groups, manifest = inspect(self.root)
        self.assertEqual(digest(groups),
                         "9c383c6472a8a174aa0041de8646f529b4fc565e77ebb47c0cbe40f56b03e820")
        report = self.cli()
        check(self.root, report, groups, manifest, True)
        for key, bad in (("file_hash", "00" * 32), ("file_len", 0), ("files", [])):
            altered = json.loads(json.dumps(report))
            altered["groups"][0][key] = bad
            with self.assertRaises(ValueError):
                check(self.root, altered, groups, manifest, True)
        report["header"]["stats"]["total_file_count"] += 1
        with self.assertRaises(ValueError):
            check(self.root, report, groups, manifest, True)

    def test_stage_log_excludes_diagnostic_json(self):
        generate(self.root, "small")
        _, log, _ = invoke(command(self.root, "probe", 1))
        ssd = probe_counts(log)["suffix_threshold"] == 65536
        self.assertEqual(stages(log), dict(selected=58, size=46, paths=46, prefix=11,
                                           suffix=10 if ssd else 11))

    def test_aliases_and_filters(self):
        r = self.root
        r.mkdir()
        (r / "original").write_bytes(b"abc")
        os.link(r / "original", r / "alias")
        (r / "symbolic").symlink_to("original")
        (r / "dangling").symlink_to("absent")
        (r / ".hidden").write_bytes(b"abc")
        (r / "empty1").touch()
        (r / "empty2").touch()
        (r / ".gitignore").write_text("copy\n")
        self.assertEqual(self.cli()["groups"], [])
        matched = self.cli("--match-links")
        self.assertEqual(sorted(Path(p).name for p in matched["groups"][0]["files"]),
                         ["alias", "original"])
        (r / "copy").write_bytes(b"abc")
        report = self.cli()
        self.assertEqual(len(report["groups"]), 1)
        self.assertEqual(sorted(Path(p).name for p in report["groups"][0]["files"]),
                         ["alias", "copy", "original"])
        self.assertEqual(report["header"]["stats"]["redundant_file_count"], 2)
        self.assertEqual(len(self.cli("--hidden")["groups"][0]["files"]), 4)
        self.assertEqual(self.cli("--max", "2")["groups"], [])

    def test_cross_prefix_xor_collision(self):
        # Both prefixes survive. Two different files have reversed ends, so
        # their XORs coincide. Full hashing must distinguish those candidates.
        r = self.root
        r.mkdir()
        for name, ends in zip("abcd", (b"AB", b"AC", b"BA", b"BD")):
            (r / name).write_bytes(ends[:1] * 4096 + b"." * 57344 + ends[1:] * 4096)
        self.assertEqual(self.cli()["groups"], [])
        report, log, _ = invoke(command(r, "probe", 1))
        counts = probe_counts(log)
        self.assertEqual(report["groups"], [])
        ssd = counts["suffix_threshold"] == 65536
        self.assertEqual(counts["suffix_hashes"], 4 if ssd else 0)
        self.assertEqual(counts["full_hash_bytes"], (2 if ssd else 4) * 65536)

    def test_inclusive_content_boundary(self):
        r = self.root
        r.mkdir()
        for n in (4095, 4096, 4097):
            for side in ("a", "b"):
                (r / f"{side}-{n}").write_bytes(b"x" * n)
        report, log, _ = invoke(command(r, "probe", 2))
        self.assertEqual([g["file_len"] for g in report["groups"]], [4097, 4096, 4095])
        counts = probe_counts(log)
        self.assertEqual(counts["prefix_hashes"], 6)
        self.assertEqual(counts["full_hash_bytes"], 2 * (4096 + 4097))


if __name__ == "__main__":
    unittest.main(verbosity=2)
