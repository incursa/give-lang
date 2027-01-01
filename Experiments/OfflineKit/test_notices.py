# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check kit and player notice inventories without requiring the Mac toolchain."""
from contextlib import redirect_stdout
from io import StringIO
import json
from pathlib import Path
import runpy
import shutil
import subprocess
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

HERE = Path(__file__).resolve().parent
ASSEMBLY = runpy.run_path(str(HERE / "assemble.py"))


class NoticeChecks(unittest.TestCase):
    def setUp(self):
        scratch = TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        root = Path(scratch.name)
        self.kit = root / "Give Mac"
        runtime = root / "10.0.1"
        runtime.mkdir()
        for filename in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"):
            (runtime / filename).write_text(filename)
        config = {"includedFrameworks": [{"name": "Microsoft.NETCore.App", "version": runtime.name}]}
        for project, name in (("Tool", "give"), ("Player", "run")):
            folder = root / project
            folder.mkdir()
            (folder / name).touch()
            (folder / (name + ".runtimeconfig.json")).write_text(json.dumps({"runtimeOptions": config}))
            shutil.copy2(HERE.parent / "ConsolePortable/Unicode-LICENSE.txt", folder)
        # The fixture only exercises file selection. Mac verification inspects real images.
        with patch.object(subprocess, "check_output", return_value="arm64\n"), redirect_stdout(StringIO()):
            ASSEMBLY["assemble"](root, runtime, self.kit)

    def test_player(self):
        lib = self.kit / "libexec"
        inventory = lib / "player.sha256"
        player = self.kit.parent / "handoff"
        player.mkdir()
        for line in inventory.read_text().splitlines():
            digest, name = line.split("  ")
            shutil.copy2(lib / name, player)
            self.assertEqual(digest, ASSEMBLY["digest"](player / name))
        for name in ("LICENSE", "NOTICE", "Unicode-LICENSE.txt", "LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"):
            self.assertTrue((player / name).is_file(), name)
        ASSEMBLY["check_player"](player)
        self.assertFalse((player / "give").exists())
        inventory.write_text("".join(line for line in inventory.read_text().splitlines(True)
                                     if not line.rstrip().endswith("  NOTICE")))
        with self.assertRaisesRegex(SystemExit, "player.sha256: NOTICE"):
            ASSEMBLY["check_notices"](self.kit)

    def test_damaged_or_missing_notice(self):
        for folder, names in (("native-tools", ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT", "ILC-NOTICES.TXT")),
                              ("editor/runtime", ("LICENSE.txt", "ThirdPartyNotices.txt"))):
            path = self.kit / folder
            path.mkdir(parents=True)
            for name in names:
                (path / name).write_text(name)
        verify = ASSEMBLY["check_notices"]
        verify(self.kit, workbench=True)
        for name in ("LICENSE", "NOTICE", "libexec/Unicode-LICENSE.txt", "libexec/THIRD-PARTY-NOTICES.TXT",
                     "Bitsets/LICENSE-Anomaly.txt", "native-tools/ILC-NOTICES.TXT", "editor/runtime/LICENSE.txt"):
            with self.subTest(name=name):
                file = self.kit / name
                saved = file.read_bytes()
                file.unlink()
                with self.assertRaises(SystemExit):
                    verify(self.kit, workbench=True)
                file.write_bytes(saved)
        (self.kit / "libexec/Unicode-LICENSE.txt").write_text("stale")
        with self.assertRaisesRegex(SystemExit, "differs from source"):
            verify(self.kit, workbench=True)

    def test_workbench_refuses_an_old_kit_before_reading_the_editor(self):
        validate = runpy.run_path(str(HERE / "Workbench/assemble_workbench.py"))["validate_kit"]
        (self.kit / "NOTICE").unlink()
        with self.assertRaisesRegex(SystemExit, "Missing or empty notice: .*NOTICE"):
            validate(self.kit, HERE.parent / "Editor", self.kit / "absent.vsix", "")


if __name__ == "__main__":
    unittest.main()
