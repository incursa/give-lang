"""Negative controls for the independent oracle and real incremental state."""
import os
from pathlib import Path
import shutil
import tempfile
import unittest

from oracle import SCENARIOS, verify
from run import HERE, TMP, find_ninja, run_case


def files(values):
    return {name: (f"{value}\n".encode(), i, 1)
            for i, (name, value) in enumerate(zip(("common", "left", "right", "total"), values))}


class OracleControls(unittest.TestCase):
    valid = [("common", "start"), ("common", "published"),
             ("right", "start"), ("left", "start"), ("left", "published"),
             ("right", "published"), ("total", "start"), ("total", "published")]

    def test_dependencies_and_width(self):
        data = files((5, 7, 15, 22))
        self.assertEqual(verify(SCENARIOS[0], 2, 0, self.valid, {}, data), 2)
        for label, events, jobs in (
                ("missing", self.valid[:-1], 2),
                ("over budget", self.valid, 1),
                ("duplicate", self.valid + self.valid[:2], 2),
                ("early join", self.valid[:4] + self.valid[6:] + self.valid[4:6], 2),
                ("swapped state", [("common", "start"), ("common", "unchanged")], 2)):
            with self.subTest(label=label), self.assertRaises(ValueError):
                verify(SCENARIOS[0], jobs, 0, events, {}, data)

    def test_bytes_and_unexpected_rewrite(self):
        before = files((5, 7, 15, 22))
        for value in [(b"022\n", 3, 1), (b"22\n", 5, 1), (b"22\n", 3, 2)]:
            with self.subTest(value=value), self.assertRaises(ValueError):
                verify(SCENARIOS[1], 1, 0, [], before, dict(before, total=value))

    def test_stale_result_cannot_pass_as_success(self):
        stale = files((7, 11, 21, 32))
        events = [("right", "start"), ("right", "failed")]
        with self.assertRaises(ValueError):
            verify(SCENARIOS[6], 1, 0, events, stale, stale)
        with self.assertRaises(ValueError):
            verify(SCENARIOS[6], 1, 1, [], stale, stale)


class RealControls(unittest.TestCase):
    def setUp(self):
        TMP.mkdir(exist_ok=True)
        self.folder = Path(tempfile.mkdtemp(prefix="ninja-control-", dir=TMP))
        self.ninja = find_ninja()
        for name in ("action.py", "build.ninja"):
            shutil.copyfile(HERE / name, self.folder / name)

    def test_missing_restat_exposes_extra_work(self):
        manifest = self.folder / "build.ninja"
        manifest.write_text(manifest.read_text().replace("  restat = 1\n", ""))
        for case in SCENARIOS[:4]:
            run_case(self.ninja, self.folder, 2, case)
        with self.assertRaisesRegex(ValueError, "restat unexpected action"):
            run_case(self.ninja, self.folder, 2, SCENARIOS[4])

    def test_corrupt_output_despite_clean_timestamps(self):
        run_case(self.ninja, self.folder, 1, SCENARIOS[0])
        target = self.folder / "total"
        stamp = target.stat()
        target.write_bytes(b"99\n")
        os.utime(target, ns=(stamp.st_atime_ns, stamp.st_mtime_ns))
        with self.assertRaisesRegex(ValueError, "noop wrong output total"):
            run_case(self.ninja, self.folder, 1, SCENARIOS[1])


if __name__ == "__main__":
    unittest.main()
