# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise the pull request policy without modifying any checkout files."""
from pathlib import Path
import runpy
import unittest
from unittest.mock import patch

RULES = runpy.run_path(str(Path(__file__).with_name("check_licenses.py")))
ROOT = RULES["ROOT"]


class LicensingTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        # Include the required metadata and representative cases, not the full build tree.
        cls.files = {p for p in RULES["tracked"]() if not RULES["marker"](p)}
        cls.files.update({p for p in RULES["metadata"](RULES["tracked"]()) if RULES["marker"](p)})
        cls.files.update({".github/workflows/licensing.yml", ".github/workflows/contributor-agreement.yml", "give"})

    def errors(self, path, replacement):
        original = Path.read_bytes

        def read(file):
            return replacement if file == ROOT / path else original(file)

        with patch.object(Path, "read_bytes", read):
            return list(RULES["check"](self.files | {path}))

    def test_directives(self):
        for name, start, marker in (("give", b"#!/bin/sh\n", "#"),
                                    ("app.cs", b"#!/usr/bin/env dotnet\n#:property A=B\n", "//"),
                                    ("app.mjs", b"", "//")):
            with self.subTest(name=name):
                self.assertEqual([], self.errors(name, start + RULES["header"](marker)))
                self.assertTrue(any("missing Give SPDX" in error for error in
                                    self.errors(name, start + b"body\n" + RULES["header"](marker))))

    def test_changed_notice_or_terms(self):
        for name in ("NOTICE", "LICENSE", "CONTRIBUTOR-AGREEMENT.md", "Experiments/Editor/client/icon.png"):
            with self.subTest(name=name):
                self.assertTrue(any(name in error for error in self.errors(name, b"changed")))

    def test_upstream_credits(self):
        for path in RULES["MIXED"]:
            with self.subTest(path=path):
                errors = list(RULES["check"](self.files - {path + ".license"}))
                self.assertTrue(any(path in error for error in errors))

    def test_new_wasm_image_needs_provenance(self):
        errors = list(RULES["check"](self.files | {"assets/other.wasm"}))
        self.assertTrue(any("assets/other.wasm" in error for error in errors))

    def test_dependency_needs_review(self):
        for value in (b'{}', b'{"license":"UNLICENSED"}'):
            data = b'{"packages":{"node_modules/example":' + value + b'}}'
            self.assertTrue(any("node_modules/example" in error for error in
                                self.errors("sample/package-lock.json", data)))

    def test_agreement_store(self):
        path = ROOT / ".github/workflows/contributor-agreement.yml"
        original = Path.read_text

        def read(file, *args):
            text = original(file, *args)
            return text.replace("signatures/", "other/") if file == path else text

        with patch.object(Path, "read_text", read):
            self.assertTrue(any("storage-path" in error for error in RULES["check"](self.files)))

    def test_agreement_instructions(self):
        original = Path.read_text

        def read(file, *args):
            if file == ROOT / "CONTRIBUTING.md":
                return original(file, *args).replace("recheck contributor agreement", "recheck")
            return original(file, *args)

        with patch.object(Path, "read_text", read):
            self.assertTrue(any("recheck-comment" in error for error in RULES["check"](self.files)))


if __name__ == "__main__":
    unittest.main()
