"""Adversarial controls for the multi-output trace, disk oracle and command contract."""
import os
from pathlib import Path
import shutil
import tempfile
import unittest

from multi import HERE, TMP, STEPS, launch
from multi_oracle import FILES, verify


def disk(*values):
    return {name: (f"{value}\n".encode(), index, 1)
            for index, (name, value) in enumerate(zip(FILES, values))}


class OracleChecks(unittest.TestCase):
    def test_fault_requires_failed_exit_and_no_log_entry(self):
        trace = [("split", "start"), ("split", "wrote", "high"), ("split", "fault", "high")]
        verify("cold-fault", 2, 1, trace, {}, disk(1), [])
        for code, log in ((0, []), (1, ["high"]), (1, ["high", "low"])):
            with self.subTest(code=code, log=log), self.assertRaises(ValueError):
                verify("cold-fault", 2, code, trace, {}, disk(1), log)

    def test_mixed_pair_requires_preservation_of_previous_low(self):
        before = disk(2, 3, 20, 3, 23)
        trace = [("split", "start"), ("split", "wrote", "high"), ("split", "fault", "high")]
        for after in (before, disk(4, 5, 20, 3, 23), disk(4, 3, 20, 3, 23) | {"low": (b"3\n", 9, 2)}):
            with self.subTest(after=after), self.assertRaises(ValueError):
                verify("mixed-fault", 2, 1, trace, before, after, [])

    def test_pair_retry_must_run_both_consumers(self):
        before = disk(6, 7, 40, 5, 45)
        after = disk(6, 7, 60, 7, 67)
        split = ["split start", "split kept high", "split kept low", "split done"]
        children = ["ones start", "tens start", "tens wrote tens", "tens done",
                    "ones wrote ones", "ones done"]
        end = ["result start", "result wrote result", "result done"]

        def replay(lines, jobs=2):
            return verify("pair-retry", jobs, 0, [line.split() for line in lines], before, after, FILES)

        valid = split + children + end
        self.assertEqual(replay(valid), 2)
        for lines in (split + end, split + split + children + end, split + end + children,
                      split + children[:-1] + end, valid[:-1]):
            with self.subTest(lines=lines), self.assertRaises(ValueError):
                replay(lines)
        with self.assertRaises(ValueError):
            replay(valid, jobs=1)


class RealNinjaCheck(unittest.TestCase):
    def test_masked_failure_publishes_wrong_result(self):
        binary = shutil.which(os.environ.get("NINJA", "ninja"))
        self.assertIsNotNone(binary, "set NINJA to the pinned executable")
        ninja = Path(binary).absolute()
        TMP.mkdir(exist_ok=True)
        folder = Path(tempfile.mkdtemp(prefix="multi-negative-", dir=TMP))
        shutil.copyfile(HERE / "multi_action.py", folder / "multi_action.py")
        # Simulate a broken wrapper which returns success after its child fails.
        manifest = (HERE / "multi.ninja").read_text().replace("$in\n", "$in || true\n")
        (folder / "build.ninja").write_text(manifest)
        launch(ninja, folder, 2, ("cold-retry", "12", ""))
        with self.assertRaisesRegex(ValueError, "both wrong disk contents"):
            launch(ninja, folder, 2, ("both", "89", "high"))
        self.assertEqual((folder / "result").read_bytes(), b"82\n")
        with self.assertRaisesRegex(ValueError, "final-noop wrong disk contents"):
            launch(ninja, folder, 2, ("final-noop", None, ""))
        self.assertEqual((folder / "final-noop.trace").read_bytes(), b"")


if __name__ == "__main__":
    unittest.main()
