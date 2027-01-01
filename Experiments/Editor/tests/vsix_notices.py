# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise the shipped extension and both folder kits without launching an editor."""
import argparse
from io import BytesIO
from pathlib import Path
import runpy
from tempfile import TemporaryDirectory
from zipfile import ZipFile

EDITOR = Path(__file__).resolve().parents[1]
KIT = runpy.run_path(str(EDITOR / "folder_kit.py"))
RULES = runpy.run_path(str(EDITOR / "vsix_notices.py"))


def check(vsix):
    with TemporaryDirectory() as scratch:
        for workbench in (False, True):
            kit = Path(scratch) / ("workbench" if workbench else "folder")
            KIT["build"](vsix, kit, workbench=workbench)
            for name in ("LICENSE", "NOTICE"):
                assert (kit / name).read_bytes() == (EDITOR.parents[1] / name).read_bytes()
            assert (kit / "Give.vsix").read_bytes() == vsix.read_bytes()

    with ZipFile(vsix) as original:
        entries = {name: original.read(name) for name in original.namelist()}
    paths = ["extension/" + name for name in RULES["PROJECT"]]
    paths += ["extension/node_modules/" + package + "/" + name
              for package, files in RULES["PACKAGES"].items() for name in files]
    for target in paths + ["extension.vsixmanifest"]:
        modified = BytesIO()
        with ZipFile(modified, "w") as copy:
            for name, data in entries.items():
                if name == target:
                    if name == "extension.vsixmanifest":
                        data = data.replace(b"extension/LICENSE.txt", b"extension/README.md")
                    elif name == "extension/LICENSE.txt":
                        continue
                    else:
                        data = b"unrelated license"
                copy.writestr(name, data)
        with ZipFile(modified) as package:
            try:
                RULES["verify"](package)
            except ValueError as exc:
                assert target.split("/")[-1] in str(exc) or target == "extension.vsixmanifest", exc
            else:
                raise AssertionError(f"Accepted changed or missing {target}")
    print(f"PASS both folder kits and {len(paths) + 1} altered archive controls")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("vsix", type=Path)
    check(parser.parse_args().vsix)
