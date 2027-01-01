# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Relocate the kit, exercise the real launcher and simulate only the folder picker and Code UI."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
from unittest.mock import patch
from zipfile import ZipFile

EDITOR = Path(__file__).resolve().parents[1]
KIT = runpy.run_path(str(EDITOR / "folder_kit.py"))


def check_workbench(vsix, scratch):
    def snapshot(folder):
        return {p.relative_to(folder).as_posix(): (p.stat().st_mode & 0o777, p.read_bytes())
                for p in folder.rglob("*") if p.is_file()}

    kit = scratch / "Give Workbench 📐"
    output = subprocess.check_output([sys.executable, "-IB", EDITOR / "folder_kit.py", "--workbench",
                                      vsix.resolve(), kit], cwd=scratch, timeout=30)
    digest = sha256(vsix.read_bytes()).hexdigest()
    assert digest.encode() in output and b"README.md" in output
    files = snapshot(kit)
    examples = KIT["workbench_examples"]()
    base = {"Give.vsix", "Give.vsix.sha256", "open_folder.py", "Open Give.command",
            "Start.md", "Inventory.md", "README.md", "Verification.md"}
    assert len(files) == 31 and set(files) == base | examples.keys() | {"LICENSE", "NOTICE"}
    for name in ("LICENSE", "NOTICE"):
        assert files[name][1] == (EDITOR.parents[1] / name).read_bytes()
    assert {p.name for p in kit.iterdir() if p.is_dir()} == {"Inventory", "Picking"}
    assert all(mode == (0o755 if name == "Open Give.command" else 0o644) for name, (mode, _) in files.items())
    assert files["Give.vsix"][1] == vsix.read_bytes() and files["Give.vsix.sha256"][1] == (digest + "\n").encode()
    assert files["Inventory.md"][1] == (EDITOR / "Inventory.md").read_bytes()
    with ZipFile(vsix) as archive:
        stamp = json.loads(archive.read("extension/server/tools/give-tools.json"))
    for token in [digest, stamp["source"], stamp["payload"]]:
        assert token.encode() in files["Verification.md"][1]
    for name, data in examples.items():
        assert files[name][1] == data
    for name, count in [("Inventory/Desk", 11), ("Inventory/Counter", 5), ("Picking/Picking", 7)]:
        assert len(json.loads(examples[name + ".gv.tests.json"])["cases"]) == count
    bins = KIT["COLLECTIONS"] / "inventory/bins/typed"
    assert examples["Inventory/Locations.gv"] == (bins / "frozen/Locations.gv").read_bytes()
    assert examples["Picking/Locations.gv"] == (bins / "Locations.gv").read_bytes()
    assert examples["Inventory/Locations.gv"] != examples["Picking/Locations.gv"]
    try:
        KIT["build"](vsix, kit, workbench=True)
    except FileExistsError:
        pass
    else:
        raise AssertionError("Overwrote a workbench")
    assert snapshot(kit) == files

    # Alter copies only. A missing, linked or malformed input leaves no output.
    isolated = scratch / "collections"
    for folder, sources in KIT["EXERCISES"].items():
        for relative in sources:
            path = isolated / relative
            path.parent.mkdir(parents=True, exist_ok=True)
            for suffix in ("", ".json", ".tests.json"):
                data = examples.get(folder + "/" + path.name + suffix)
                if data is not None:
                    path.with_name(path.name + suffix).write_bytes(data)
    rejected = scratch / "Invalid"

    def refuse(reason, archive=vsix):
        try:
            KIT["build"](archive, rejected, workbench=True)
        except (ValueError, FileNotFoundError) as error:
            assert reason in str(error) and not rejected.exists(), error
        else:
            raise AssertionError("Packaged an invalid exercise")

    stale = scratch / "stale.vsix"
    with ZipFile(vsix) as original, ZipFile(stale, "w") as changed:
        for item in original.infolist():
            data = original.read(item)
            if item.filename == "extension/server/tools/give-tools.json":
                data += b" "
            changed.writestr(item, data)
    refuse("Mismatch in server/tools/give-tools.json", stale)

    with patch.dict(KIT["build"].__globals__, COLLECTIONS=isolated):
        (isolated / "sets/Set.gv.tmp").write_bytes(b"ignore")
        assert KIT["workbench_examples"]() == examples
        cases = isolated / "sets/Picking.gv.tests.json"
        cases.unlink()
        refuse(cases.name)
        cases.symlink_to(kit / "Picking/Picking.gv.tests.json")
        refuse("regular exercise file")
        cases.unlink()
        cases.write_bytes(b'{"schema":"give.tests.v2","cases":[{"input":"2","value":"1"}]}')
        refuse("give.tests.v1")
        cases.write_bytes(b'{"schema":"give.tests.v1","cases":[{"input":"2","value":"1","value":"2"}]}')
        refuse("Duplicate JSON key")
        cases.write_bytes(b'{"schema":"give.tests.v1","cases":[{"input":"2","value":"2147483648"}]}')
        refuse("give.tests.v1")
        cases.write_bytes(examples["Picking/Picking.gv.tests.json"])
        project = isolated / "sets/Picking.gv.json"
        project.write_bytes(examples["Picking/Set.gv.json"])
        refuse("give.project.v3")
        project.write_bytes(examples["Picking/Picking.gv.json"])
        (isolated / "inventory/bins/typed/Locations.gv").write_bytes(examples["Inventory/Locations.gv"])
        refuse("bin owner for Picking")
    print("PASS Workbench inputs, separate owners, digests, modes and refusals")


def check(vsix, scratch):
    original = vsix.read_bytes()
    source = scratch / "Distribution"
    digest = KIT["build"](vsix, source)
    assert digest == sha256(original).hexdigest()
    kit = scratch / "Give Kit 📐"
    source.rename(kit)
    launcher = kit / "Open Give.command"
    assert {p.name for p in kit.iterdir()} == {
        "Give.vsix", "Give.vsix.sha256", "open_folder.py", launcher.name, "Start.md", "LICENSE", "NOTICE"}
    for name in ("LICENSE", "NOTICE"):
        assert (kit / name).read_bytes() == (EDITOR.parents[1] / name).read_bytes()
    guide = (kit / "Start.md").read_text(encoding="utf-8")
    assert guide.count("```gv\n") == 2 and "## Use the checkout task" not in guide
    assert "Give: Test Bound Cases" in guide and "Bench.gv.tests.json" in guide
    assert "Give: Debug Local HTTP" in guide and "8454661" in guide and "3000" in guide
    check_workbench(vsix, scratch)
    help_text = subprocess.check_output([launcher, "--help"], cwd=scratch, timeout=10)
    assert b"choose on macOS" in help_text
    run = runpy.run_path(str(kit / "open_folder.py"))
    subprocess.run(["/usr/bin/osacompile", "-o", scratch / "test.scpt", "-e", run["PICK"]],
                   check=True, timeout=10)
    project = scratch / "First lessons 📐"
    with patch.object(sys, "argv", ["open_folder.py"]), patch.object(subprocess, "run") as pick, \
            patch.object(subprocess, "Popen") as launch:
        pick.return_value = subprocess.CompletedProcess([], 0, "\n", "")
        assert run["main"]() == 0
        launch.assert_not_called()
        pick.return_value = subprocess.CompletedProcess([], 0, f"{project}/\n", "")
        launch.return_value.__enter__.return_value.wait.return_value = 0
        assert run["main"]() == 0
        launch.assert_called_once()
        command, = launch.call_args.args
        assert command[0] == str(run["CODE"]) and command[-1] == str(project)
        assert not any("disable-workspace-trust" in arg for arg in command)
        assert project.is_dir() and not list(project.iterdir())
        assert not launch.call_args.kwargs["cwd"].exists()  # Temporary profile was removed.
        assert pick.call_count == 2
    # Do not create a project or a private profile on corrupt or missing input.
    bad = scratch / "Do not create"
    archive = kit / "Give.vsix"
    archive.write_bytes(original[:-1])
    box = scratch / "box"
    try:
        run["prepare"](box, bad, archive, digest)
    except ValueError as error:
        assert "SHA-256" in str(error)
    else:
        raise AssertionError("Accepted a different archive")
    assert not bad.exists() and not box.exists()
    try:
        KIT["build"](vsix, kit)
    except FileExistsError:
        pass
    else:
        raise AssertionError("Overwrote a previous kit")
    assert archive.read_bytes() == original[:-1]
    rogue = scratch / "Unexpected"
    shutil.copyfile(vsix, rogue)
    try:
        run["prepare"](box, scratch, rogue, digest)
    except ValueError as error:
        assert "separate" in str(error)
    else:
        raise AssertionError("Allowed the tools and profile inside the workspace")
    print("PASS folder kit, relocated launcher, cancellation, path, profile cleanup, archive guards")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("vsix", type=Path)
    with TemporaryDirectory(prefix="Give package ") as tmp:
        check(parser.parse_args().vsix, Path(tmp).resolve())
