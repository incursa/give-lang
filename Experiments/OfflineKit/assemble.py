# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Combine two local self-contained osx-arm64 publishes without a second runtime copy."""
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import sys

HERE = Path(__file__).resolve().parent
EXAMPLES = ("Assembly", "Queues", "Labels", "Seats", "Text", "Bitsets", "Chain", "Split", "Kiosk", "Units")
PROJECT = ("LICENSE", "NOTICE")
DOTNET = ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT")
PLAYER_NOTICES = (*PROJECT, *DOTNET, "Unicode-LICENSE.txt")


def require(ok, message):
    if not ok:
        raise SystemExit(message)


def digest(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()


def check_notice(file, source=None):
    require(file.is_file() and not file.is_symlink() and file.read_bytes().strip(),
            f"Missing or empty notice: {file}")
    if source is not None:
        require(digest(file) == digest(source), f"Notice differs from source: {file}")


def check_player(lib):
    for name in PROJECT:
        check_notice(lib / name, HERE.parents[1] / name)
    check_notice(lib / "Unicode-LICENSE.txt", HERE.parent / "ConsolePortable/Unicode-LICENSE.txt")
    for name in DOTNET:
        check_notice(lib / name)


def check_notices(kit, *, native=False, workbench=False):
    lib = kit / "libexec"
    check_player(lib)
    inventory = (lib / "player.sha256").read_text().splitlines()
    for name in PLAYER_NOTICES:
        require(inventory.count(f"{digest(lib / name)}  {name}") == 1,
                f"Missing or stale player notice in player.sha256: {name}")
    for name in PROJECT:
        check_notice(kit / name, lib / name)
    check_notice(kit / "Bitsets/LICENSE-Anomaly.txt", HERE.parents[1] / "examples/bitset/LICENSE-Anomaly.txt")
    if native or workbench:
        for name in (*DOTNET, "ILC-NOTICES.TXT"):
            check_notice(kit / "native-tools" / name)
    if workbench:
        for name in ("LICENSE.txt", "ThirdPartyNotices.txt"):
            check_notice(kit / "editor/runtime" / name)


def assemble(published, runtime, target):
    player, tool = published / "Player", published / "Tool"
    lib = target / "libexec"
    target.mkdir()
    lib.mkdir()
    for folder, exe in [(player, "run"), (tool, "give")]:
        conf = json.loads((folder / (exe + ".runtimeconfig.json")).read_text())["runtimeOptions"]
        require(conf.get("includedFrameworks") == [{"name": "Microsoft.NETCore.App", "version": runtime.name}],
                f"Self-contained runtime mismatch for {exe}")
        for file in sorted(folder.iterdir()):
            require(file.is_file() and not file.is_symlink() and not file.name.endswith(".pdb"), str(file))
            dest = lib / file.name
            if dest.exists():
                require(digest(file) == digest(dest), f"Two versions of {file.name}")
            else:
                shutil.copy2(file, dest)
    for name in DOTNET:
        shutil.copy2(runtime / name, lib / name)
    # The checked player travels without the kit. Its inventory copies only libexec files.
    for name in PROJECT:
        shutil.copy2(HERE.parents[1] / name, target / name)
        shutil.copy2(target / name, lib / name)
    names = sorted({file.name for file in player.iterdir()} | set(PLAYER_NOTICES))
    require("Monad.Compiler.dll" not in names and "run" in names, "Unexpected player contents")
    (lib / "player.sha256").write_text("".join(f"{digest(lib / name)}  {name}\n" for name in names))
    native = [lib / name for name in ("give", "run", "createdump", "Monad.Library")] + sorted(lib.glob("*.dylib"))
    for file in native:
        arch = subprocess.check_output(["/usr/bin/lipo", "-archs", file], text=True).strip()
        require(arch == "arm64", f"Unexpected architecture {arch}: {file}")
        loads = subprocess.check_output(["/usr/bin/otool", "-l", file], text=True)
        rpaths = [line.strip().split(" (offset")[0] for line in loads.splitlines() if line.strip().startswith("path ")]
        require(all(p == "path @loader_path" for p in rpaths), f"Unexpected search paths: {rpaths}")
        for line in subprocess.check_output(["/usr/bin/otool", "-L", file], text=True).splitlines()[1:]:
            dep = line.strip().split(" (compatibility version")[0]
            require(dep.startswith(("/usr/lib/", "/System/Library/")) or
                    dep == "@rpath/" + file.name or
                    (rpaths and dep == "@rpath/" + Path(dep).name and (lib / Path(dep).name).is_file()), f"Unexpected dependency: {file.name} -> {dep}")
    shutil.copy2(HERE / "launch.sh", target / "give")
    (target / "give").chmod(0o755)
    examples = target / "Bitsets"
    examples.mkdir()
    for file in ("Bitsets.gv", "LICENSE-Anomaly.txt"):
        shutil.copy2(HERE.parents[1] / "examples/bitset" / file, examples)
    shutil.copy2(HERE.parent / "TypesBcl/Binary/BitOperations.gv", examples)
    for directory, name, libraries in [
        ("Seats", "Seats", ("Binary/BitOperations.gv", "Binary/Wrapping.gv")),
        ("Text", "Window", ("ScalarText/Units.gv", "ScalarText/Positions.gv", "ScalarText/Cursor.gv")),
        ("Text", "Caret", ()),
        ("Kiosk", "Kiosk", ()),
        ("Kiosk", "Till", ()),
        ("Split", "Kiosk", ()),
    ]:
        folder = target / directory
        folder.mkdir(exist_ok=True)
        for suffix in (".gv", ".gv.tests.json", ".gv.json"):
            file = name + suffix
            template = file + ".in" if suffix == ".gv.json" else file
            shutil.copy2(HERE / directory / template, folder / file)
        for source in libraries:
            shutil.copy2(HERE.parent / "TypesBcl" / source, folder)
    # Copy only the sources and saved cases the lessons use.
    groups = {
        "Queues": ("examples/collections", ("Buckets", "buckets/Sorter", "buckets/Dispatch"), ("Sorter", "Dispatch")),
        "Labels": ("Experiments/TypesBcl", ("Radix/Radix", "Radix/Hex", "Json/JsonStrings", "Json/LabelLine"), ("LabelLine",)),
    }
    for directory, (root, projects, cases) in groups.items():
        lesson = target / directory
        lesson.mkdir()
        for stem in projects:
            source = HERE.parents[1] / root / (stem + ".gv")
            shutil.copy2(source, lesson)
            shutil.copy2(source.with_suffix(".gv.json"), lesson)
            if source.stem in cases:
                shutil.copy2(source.with_suffix(".gv.tests.json"), lesson)
    assembly = target / "Assembly"
    assembly.mkdir()
    sources = HERE.parents[1] / "examples/collections/assembly"
    for name in ("Parts.gv", "Assembly.gv", "Estimate.gv"):
        for suffix in ("", ".json"):
            shutil.copy2(sources / (name + suffix), assembly)
    shutil.copy2(sources / "Estimate.gv.tests.json", assembly)
    shutil.copy2(HERE / "Split/Rates.gv", target / "Split/Rates.gv")
    # Keep the Console caller and all seven expectations identical when
    # the sheet calculation moves into its own library.
    chain = target / "Chain"
    chain.mkdir()
    for name in ("Kiosk.gv", "Kiosk.gv.json", "Kiosk.gv.tests.json"):
        shutil.copy2(target / "Split" / name, chain)
    for name in ("Rates.gv", "Layout.gv"):
        shutil.copy2(HERE / "Chain" / name, chain)
        shutil.copy2(HERE / "Chain" / (name + ".json.in"), chain / (name + ".json"))
    # Ship the exact two sources and saved cases from the editor lesson.
    units = target / "Units"
    units.mkdir()
    lesson = (HERE.parents[1] / "examples/learn/Units.md").read_text(encoding="utf-8")
    library, caller = re.findall(r"^```gv\n(.*?)^```$", lesson, re.M | re.S)
    cases, = re.findall(r"^```json\n(.*?)^```$", lesson, re.M | re.S)
    for name, source in (("Length.gv", library), ("Bench.gv", caller)):
        (units / name).write_text(source, encoding="utf-8")
        (units / (name + ".json")).write_text(json.dumps(dict(schema="give.project.v3", source=name)))
    (units / "Bench.gv.tests.json").write_text(cases, encoding="utf-8")
    require({path.name for path in target.iterdir() if path.is_dir()} == {"libexec", *EXAMPLES},
            "Keep the portable and native examples in sync")
    shutil.copy2(HERE / "Start.md", target / "Start.md")
    check_notices(target)
    print(f"PASS {len(native)} arm64 images, .NET {runtime.name}, {len(names)} player files")


if __name__ == "__main__":
    assemble(*(Path(arg) for arg in sys.argv[1:]))
