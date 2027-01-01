# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Extract and check the combined offline Give and editor package on a Mac."""
from __future__ import annotations

from argparse import ArgumentParser
from hashlib import sha256
import base64
import json
import os
from pathlib import Path
import re
import runpy
import shutil
import subprocess
from tempfile import TemporaryDirectory
from urllib.parse import unquote
from zipfile import ZipFile


def require(condition, message):
    if not condition:
        raise ValueError(message)


def inventory(root):
    items = {}
    for path in root.rglob("*"):
        relative = path.relative_to(root).as_posix()
        if path.is_symlink():
            require(path.resolve(strict=True).is_relative_to(root), f"External link {relative}")
            content = os.readlink(path)
            require(not os.path.isabs(content), f"Absolute link {relative}")
        elif path.is_file():
            content = sha256(path.read_bytes()).hexdigest()
        elif path.is_dir():
            continue
        else:
            raise ValueError(f"Unexpected entry {relative}")
        items[relative] = (path.lstat().st_mode, content)
    return items


def check_guides(kit):
    count = 0
    for guide in kit.glob("*.md"):
        for link in re.findall(r"\]\(([^)]+)\)", guide.read_text(encoding="utf-8")):
            name, _, anchor = link.partition("#")
            target = (kit / unquote(name)).resolve() if name else guide
            require(target.is_relative_to(kit) and target.is_file(), f"{guide.name} {link}")
            if anchor:
                heads = re.findall(r"^#+ +(.+)$", target.read_text(encoding="utf-8"), re.M)
                require(anchor in {s.lower().replace(" ", "-") for s in heads}, link)
            count += 1
    return count


def check_programs(kit, work, native):
    home, empty, temp, owner = [work / name for name in ("home", "empty", "temp", "new owner 📐")]
    for folder in home, empty, temp, owner:
        folder.mkdir()
    env = {"HOME": str(home), "PATH": str(empty), "TMPDIR": str(temp)+"/", "TEMP": str(temp),
           "TMP": str(temp), "DOTNET_ROOT": str(empty), "DOTNET_ROOT_ARM64": str(empty),
           "DOTNET_PROCESSOR_COUNT": "1", "DOTNET_EnableDiagnostics": "0", "DOTNET_MULTILEVEL_LOOKUP": "0"}

    def run(*args, command=kit / "give", data=b"", fail=False):
        result = subprocess.run([command, *args], cwd=owner, env=env, input=data,
                                capture_output=True, timeout=60)
        require(result.returncode == int(fail), (args, result.returncode, result.stderr, result.stdout))
        return result.stdout

    run(*(["--native"] if native else []), command=kit / "Check this Mac.command")
    runtime = kit / "editor/runtime/dotnet"
    require(not run("--list-sdks", command=runtime), "Unexpected SDK")
    frameworks = run("--list-runtimes", command=runtime).decode().splitlines()
    require(len(frameworks) == 2 and all(str(kit) in row for row in frameworks), frameworks)
    # Start the app without the kit, compiler, or sources.
    standalone = owner / "Counter"
    shutil.copy2(kit / "Shop builds/aot/GiveApp", standalone)
    require(run(command=standalone, data=b"13\n") == b"How many labels?\nPrice 160 cents\n", "standalone shop")
    require(b"Price 160 cents" in run(command=kit / "Try the shop.command", data=b"13\n"), "shop launcher")
    for lesson in ("DayPass", "Invoice", "Split", "Seats", "Queues"):
        shutil.copytree(kit / lesson, owner / lesson)
    run("test", "DayPass/DayPass.gv")
    run("test", "Invoice/Invoice.gv")
    run("test", "--component", "Sorter.Route", "--source", "Queues/Buckets.gv", "Queues/Sorter.gv")
    seats = ("--source", "Seats/BitOperations.gv", "Seats/Seats.gv")
    run("test", *seats)
    expected = b"Seat (0 to 63)?\nReserved 3 of 64\nMask 13835058055282163713\n"
    require(run("run", *seats, data=b"62\n") == expected, "Checked reservation")
    if native:
        run("native", "--player", *seats, "Reservations")
        require(run(command=owner / "Reservations", data=b"62\n") == expected, "Explicit checked player reservation")
    library = owner / "Split/Rates.gv"
    kiosk = ("--source", library, "Split/Kiosk.gv")
    quote = ("--source", library, "Split/Estimate.gv")
    for pair in (kiosk, quote):
        run("test", *pair)
    manifests = {}
    for target, filename in (("cil", "GiveConsole.dll"), ("wasm", "GiveConsole.wasm"), ("aot", "GiveApp")):
        sample = kit / "Shop builds" / target
        api = json.loads((sample / "api.json").read_bytes())
        require(api["target"] == target and api["program"] == "console" and api["file"] == filename and
                api["imageSha256"] == sha256((sample / filename).read_bytes()).hexdigest(), (sample, api))
        manifests[target] = api
        if target == "aot" and not native:
            continue
        built = owner / f"Price {target}"
        run("compile", "--target", target, *kiosk, built)
        current = json.loads((built / "api.json").read_bytes())
        require(current["planSha256"] == api["planSha256"] and current["cilSha256"] == api["cilSha256"],
                (built, current))
        if target != "aot":
            require((sample / filename).read_bytes() == (built / filename).read_bytes(), built)
    require(len({api["planSha256"] for api in manifests.values()}) == 1 and
            manifests["aot"]["cilSha256"] == manifests["cil"]["imageSha256"], manifests)
    require(run(owner / "Price cil/GiveConsole.dll", command=runtime, data=b"13\n") ==
            b"How many labels?\nPrice 160 cents\n", "Compiled shop under bundled .NET")
    run("build", *kiosk, "Showcase")
    if native:
        for path in (standalone, owner / "Price aot/GiveApp"):
            headers = subprocess.check_output(["/usr/bin/otool", "-l", path])
            libs = subprocess.check_output(["/usr/bin/otool", "-L", path]).splitlines()[1:]
            require(b"__give_plan" not in headers and b"LC_RPATH" not in headers and libs and
                    all(line.strip().startswith((b"/usr/lib/", b"/System/Library/")) for line in libs), path)
        for file, main in [("DayPass", "Journey"), ("Invoice", "Bill")]:
            run("compile", "--target", "aot", f"{file}/{file}.gv", main)
            for case in json.loads((owner / file / f"{file}.gv.tests.json").read_bytes())["cases"]:
                fault = case.get("failure")
                text = case["input"]
                result = subprocess.run([owner / main / "GiveApp", *([text] if main == "Bill" else [])],
                                        input=b"" if main == "Bill" else text.encode(), cwd=owner,
                                        env=env, capture_output=True, timeout=10)
                require((result.returncode, result.stdout, result.stderr) ==
                        (1 if fault else case["exit"], case["stdout"].encode(), (fault+"\n").encode() if fault else b""),
                        (main, case, result))
        run("compile", "--target", "aot", *quote, "Estimate")
    page = (kit / "Compare prices.html").read_text(encoding="utf-8")
    for index, cents in enumerate((160, 180)):
        if index:
            library.write_text(library.read_text().replace(" = 80;", " = 90;"))
            run("test", *kiosk, fail=True)
            run("test", *quote, fail=True)
            if native:
                run("compile", "--target", "aot", *kiosk, "New price")
                require(run(command=owner / "New price/GiveApp", data=b"13\n") ==
                        b"How many labels?\nPrice 180 cents\n", "Edited shop")
        expected = f"How many labels?\nPrice {cents} cents\n".encode()
        require(run("run", *kiosk, data=b"13\n") == expected, "Kiosk")
        require(run("run", *quote, "13") == f"{cents}\n".encode(), "Estimate")
        files = owner / f"Export{index}"
        run("targets", *quote, files)
        wasm = (files / "GiveNumeric.wasm").read_bytes()
        require(base64.b64encode(wasm).decode() in page and sha256(wasm).hexdigest() in page,
                "Wrong WebAssembly module in print shop")
    require(run(command=owner / "Showcase/run", data=b"13\n") ==
            b"How many labels?\nPrice 160 cents\n", "Previous folder changed")
    if native:
        require(run(command=owner / "Price aot/GiveApp", data=b"13\n") ==
                b"How many labels?\nPrice 160 cents\n", "Previous executable changed")
        require(run(command=owner / "Estimate/GiveApp", data=b"13\n-1\n322122541\n12\n") ==
                b"0,160\n4,0\n1,0\n0,80\n", "Previous numeric executable changed")


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("stage", type=Path, help="Trusted local output from assemble_workbench.py")
    parser.add_argument("--native", action="store_true", help="Also exercise the Apple linker")
    parser.add_argument("--compare", type=Path, help="A previously tested unpacked Give for Mac")
    args = parser.parse_args()
    stage = args.stage.resolve(strict=True)
    kit = stage / "Give for Mac"
    expected = inventory(kit)
    archive = stage / "Give for Mac.zip"
    checksum = stage / "SHA256SUMS"
    if not checksum.exists():
        checksum = stage / "Give for Mac.zip.sha256"
    digest = sha256(archive.read_bytes()).hexdigest()
    require(f"{digest}  {archive.name}" in checksum.read_text().splitlines(), "Wrong kit checksum")
    with ZipFile(archive) as z:
        names = z.namelist()
        require(len(set(names)) == len(names), "Duplicate archive paths")
        require({n for n in names if not n.endswith("/")} == {kit.name + "/" + f for f in expected},
                "Archive and folder disagree")
        require(all(n.startswith(kit.name + "/") and ".." not in Path(n).parts for n in names),
                "Unexpected archive path")
    if args.compare:
        require(inventory(args.compare.resolve(strict=True)) == expected, "The reference kit differs")
    with TemporaryDirectory(prefix="give-verify.") as tmp:
        test = Path(tmp).resolve()
        subprocess.run(["/usr/bin/ditto", "-x", "-k", archive, test], check=True, timeout=90)
        extracted = test / kit.name
        require(inventory(extracted) == expected, "Extraction changed a file, mode or link")
        offline = Path(__file__).resolve().parents[1]
        runpy.run_path(str(offline / "assemble.py"))["check_notices"](extracted, workbench=True)
        with ZipFile(extracted / "editor/Give.vsix") as extension:
            runpy.run_path(str(offline.parent / "Editor/vsix_notices.py"))["verify"](extension)
        links = check_guides(extracted)
        check_programs(extracted, test, args.native)
        require(inventory(extracted) == expected, "The installation was modified by a check")
    manifest = sha256(json.dumps(sorted(expected.items()), separators=(",", ":")).encode()).hexdigest()
    print(f"PASS {len(expected)} files and links, {links} guide destinations, native={args.native}")
    print(f"Content manifest {manifest}")


if __name__ == "__main__":
    main()
