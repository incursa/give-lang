# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Prepare a private macOS folder launcher from a matching, locally built Give VSIX."""
import argparse
from hashlib import sha256
from io import BytesIO
import json
from pathlib import Path
import runpy
import shutil
from tempfile import TemporaryDirectory
import zipfile

EDITOR = Path(__file__).resolve().parent
CLIENT = EDITOR / "client"
GUIDE = EDITOR.parents[1] / "examples/learn/Units.md"
COLLECTIONS = EDITOR.parents[1] / "examples/collections"
EXERCISES = {
    "Inventory": ("FrozenDictionary.gv", "inventory/Length.gv", "inventory/bins/typed/frozen/Stock.gv",
                  "inventory/bins/typed/frozen/Locations.gv", "inventory/bins/Desk.gv", "inventory/bins/typed/Counter.gv"),
    "Picking": ("sets/Set.gv", "inventory/bins/typed/Locations.gv", "sets/Picking.gv"),
}
CALLERS = {"Inventory/Desk.gv", "Inventory/Counter.gv", "Picking/Picking.gv"}
COMMAND = b"""#!/bin/sh
set -eu
here=$(CDPATH= cd -P -- "$(dirname -- "$0")" && pwd)
exec python3 -IB "$here/open_folder.py" "$@"
"""
README = """# Give Workbench

On a Mac with VS Code in Applications, Python 3.10 or later and the .NET 10 SDK, choose one exercise.
Double-click **Open Give.command** and select your working folder. Keep Terminal open while you work.
This launches a temporary VS Code profile and leaves your usual installation alone.

* **Measure a cut.** Copy the **Inventory** folder outside the kit. Follow [the inventory lesson](Inventory.md)
  to bind Desk and four libraries. Use **Give: Run With Input** to try bin 7. Expect 3302.
* **Count stops.** Copy **Picking** separately and follow [the picking lesson](Inventory.md#count-distinct-stops).
  Bin 7 repeats a stop. Bin 8 adds a fourth.
* **Debug a request.** Choose an empty folder and follow [the units lesson](Start.md)
  to stop at a breakpoint while a local HTTP request waits.

Inventory and Picking use different definitions of the same bin type. Keep the two folders separate.
See [verification instructions](Verification.md) for checks you can repeat.
"""


def unique(pairs):
    values = dict(pairs)
    if len(values) != len(pairs):
        raise ValueError("Duplicate JSON key.")
    return values


def valid_case(row):
    def number(text):
        if not isinstance(text, str) or len(text) > 11 or not text.removeprefix("-").isdecimal():
            return False
        n = int(text)
        return -(1 << 31) <= n < 1 << 31 and str(n) == text

    return (isinstance(row, dict) and len(row) == 2 and number(row.get("input"))
            and (number(row.get("value")) or row.get("failure") in
                 ("Overflow", "DivisionByZero", "Contract", "Bounds", "InvalidValue")))


def read_exercise(path, suffix):
    source = path.with_name(path.name + suffix)
    limit = 16384 if suffix == ".json" else 1 << 20
    if source.resolve(strict=True) != source or not source.is_file() or source.stat().st_size > limit:
        raise ValueError(f"Expected a regular exercise file within its size limit. {source}")
    data = source.read_bytes()
    text = data.decode("utf-8")
    if not text.strip():
        raise ValueError(f"Empty exercise file. {source}")
    if not suffix:
        return data
    doc = json.loads(text, object_pairs_hook=unique)
    if suffix == ".json":
        if doc != {"schema": "give.project.v3", "source": path.name}:
            raise ValueError(f"Expected a matching give.project.v3 file. {source}")
    elif not (isinstance(doc, dict) and len(doc) == 2 and doc.get("schema") == "give.tests.v1"
              and isinstance(doc.get("cases"), list) and 1 <= len(doc["cases"]) <= 256
              and all(map(valid_case, doc["cases"]))):
        raise ValueError(f"Expected signed integer give.tests.v1 cases. {source}")
    return data


def workbench_examples():
    """One selection for the distributor and the desktop tests. Never glob a learner's files."""
    files = {}
    for folder, sources in EXERCISES.items():
        for relative in sources:
            path = COLLECTIONS / relative
            name = folder + "/" + path.name
            if name in files:
                raise ValueError(f"Duplicate exercise file. {name}")
            suffixes = ("", ".json", ".tests.json") if name in CALLERS else ("", ".json")
            for suffix in suffixes:
                files[name + suffix] = read_exercise(path, suffix)
        owner = files[folder + "/Locations.gv"]
        if b"equality(number);" not in owner or (b"ordinal(number);" in owner) != (folder == "Inventory"):
            raise ValueError(f"Check the bin owner for {folder}.")
    return files


def verify(payload):
    tools = runpy.run_path(str(EDITOR / "run_tools.py"))
    if not tools["matches"](CLIENT):
        raise ValueError("Publish the current editor tools before packaging.")
    required = {"package.json", "language.json", "grammar.json", "pinnedGrammar.json", "localRequests.json",
                "node_modules/vscode-languageclient/package.json"}
    required.update(p.name for p in CLIENT.glob("*.js"))
    required.update(p.relative_to(CLIENT).as_posix() for p in (CLIENT / "server").rglob("*")
                    if p.is_file() and p.suffix != ".pdb")
    # Use one read of the exact archive we will distribute. Compare the
    # client and server too, since the tool stamp covers the tools only.
    with zipfile.ZipFile(BytesIO(payload)) as archive:
        runpy.run_path(str(EDITOR / "vsix_notices.py"))["verify"](archive)
        seen = set()
        for item in archive.infolist():
            if not item.filename.startswith("extension/"):
                continue
            name = item.filename.removeprefix("extension/")
            if not name or name in seen or Path(name).is_absolute() or ".." in Path(name).parts:
                raise ValueError("Invalid extension package member.")
            source = CLIENT / ("README.md" if name == "readme.md" else name)
            if not source.is_file() or source.read_bytes() != archive.read(item):
                raise ValueError(f"Repackage the current editor. Mismatch in {name}.")
            seen.add(name)
        if required - seen:
            raise ValueError(f"Incomplete Give package. Missing {sorted(required - seen)[0]}.")
        return json.loads(archive.read("extension/server/tools/give-tools.json"))


def build(archive, destination, *, workbench=False):
    if destination.exists() or destination.is_symlink():
        raise FileExistsError(f"Choose a new directory. {destination} already exists.")
    files = workbench_examples() if workbench else {}
    for name in ("LICENSE", "NOTICE"):
        files[name] = (EDITOR.parents[1] / name).read_bytes()
    payload = archive.read_bytes()
    stamp = verify(payload)
    digest = sha256(payload).hexdigest()
    guide, separator, _ = GUIDE.read_text(encoding="utf-8").partition("\n## Use the checkout task\n")
    if not separator or guide.count("```gv\n") != 2:
        raise ValueError("Expected the two-file live lesson in Units.md.")
    files.update({"Give.vsix": payload, "Give.vsix.sha256": (digest + "\n").encode("ascii"),
                  "Start.md": (guide.rstrip() + "\n").encode(), "open_folder.py": (EDITOR / "open_folder.py").read_bytes(),
                  "Open Give.command": COMMAND})
    if workbench:
        files["Inventory.md"] = (EDITOR / "Inventory.md").read_bytes()
        if "## Count distinct stops" not in files["Inventory.md"].decode("utf-8"):
            raise ValueError("Expected the Picking exercise in Inventory.md.")
        files["README.md"] = README.encode()
        files["Verification.md"] = f"""# Verify Give Workbench

Use a kit from a source you trust. In Terminal, open the kit directory and run
`shasum -a 256 Give.vsix`. Compare the first column with `Give.vsix.sha256`
and the VSIX digest below. This comparison checks that the extension bytes match.

* VSIX SHA-256 `{digest}`
* Tool source SHA-256 `{stamp['source']}`
* Tool payload SHA-256 `{stamp['payload']}`

Follow [the binding instructions](Inventory.md). Run **Give: Test Bound Cases**
for Desk, Counter and Picking in turn. Expect 11, 5 and 7 cases in checked and prepared modes.
Try the edit in the lesson, confirm that a prediction fails and restore the original file.
Use [the separate units example](Start.md) for live HTTP debugging.
""".encode()
    with TemporaryDirectory(prefix="give-folder-kit-") as temp:
        root = Path(temp)
        for name, data in files.items():
            path = root / name
            if path.parent != root:
                path.parent.mkdir(exist_ok=True)
                path.parent.chmod(0o755)
            path.write_bytes(data)
            path.chmod(0o755 if name == "Open Give.command" else 0o644)
        shutil.copytree(root, destination)
    return digest


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--workbench", action="store_true", help="include the Inventory and Picking exercises")
    parser.add_argument("vsix", type=Path)
    parser.add_argument("new_directory", type=Path)
    args = parser.parse_args()
    try:
        print("Give.vsix SHA-256", build(args.vsix, args.new_directory, workbench=args.workbench))
        print("Open", args.new_directory / ("README.md" if args.workbench else "Start.md"))
    except (OSError, ValueError, zipfile.BadZipFile) as error:
        parser.exit(1, f"Could not create Give kit. {error}\n")
