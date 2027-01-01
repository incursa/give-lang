"""Run after build.sh. All test inputs live inside a disposable generated tree."""
import os
from pathlib import Path
import subprocess
import tempfile
import unittest

if __package__:
    from . import run
else:
    import run


class ExistenceTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(dir=run.WORK)
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)

    def test_mixed_paths_and_offsets(self):
        hits = []
        needle = run.MARKER.encode()
        # Marker at offset zero, end of first half, start of second, and end of last line.
        offsets = (0, run.HALF - len(needle) - 1, run.HALF, 2 * run.HALF - len(needle) - 1)
        for i, offset in enumerate(offsets):
            path = self.root / f"item {i}\n.log"
            data = bytearray(run.fixture(i, "missing"))
            data[offset:offset + len(needle)] = needle
            path.write_bytes(data)
            hits.append(os.fsencode(path))
        miss = run.fixture(5, "first").replace(needle, needle.lower())
        (self.root / "miss.log").write_bytes(miss)
        for engine in run.ENGINES:
            cmd = run.command(engine, self.root)
            with self.subTest(engine=engine):
                if engine == "ref":
                    run.validate(run.launch(cmd)[0], sorted(hits))
                else:
                    result, _ = run.launch(cmd + ["--audit"])
                    run.validate(result, sorted(hits), [5, 5, 3, 8 * run.HALF, 4])

    def test_no_hit(self):
        (self.root / "miss.log").write_bytes(run.fixture(2, "missing"))
        for engine in run.ENGINES:
            run.validate(run.launch(run.command(engine, self.root))[0], [])

    def test_invalid_fixture_is_error_not_miss(self):
        path = self.root / "file.log"
        for data in (b"short\n", b"x" * 65536):
            path.write_bytes(data)
            for engine in ("jit", "aot"):
                result, _ = run.launch(run.command(engine, self.root))
                self.assertEqual(result.returncode, 2)
                self.assertFalse(result.stdout)
                self.assertTrue(result.stderr)

    def test_oracle_rejects_duplicates_bad_delimiters_and_exit(self):
        for status, stdout in ((0, b"x\0x\0"), (0, b"x"), (1, b"x\0"), (0, b"y\0")):
            with self.assertRaises(ValueError):
                run.validate(subprocess.CompletedProcess([], status, stdout, b""), [b"x"])

    def test_design(self):
        cells = list(run.order())
        self.assertEqual(len(cells), 150)
        self.assertEqual(set(cells), {(block, case, engine) for block in range(-1, 9)
                                     for case in run.CASES for engine in run.ENGINES})
        self.assertEqual(run.runtime(), {"jit": "10.0.16 1 True", "aot": "10.0.16 1 False"})
        run.pins()


if __name__ == "__main__":
    unittest.main()
