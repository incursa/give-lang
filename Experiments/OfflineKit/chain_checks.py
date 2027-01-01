# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""A Console caller imports pricing, which in turn imports sheet layout."""
from hashlib import sha256
import json
import shutil
import subprocess

from console_checks import check_direct, check_image, exercise, require


def prepare(call, kit, project, inbox, env, native):
    work = project / "Two libraries [shop]"
    shutil.copytree(kit / "Chain", work)
    layout, rates, caller = (work / (name + ".gv") for name in ("Layout", "Rates", "Kiosk"))
    originals = {path: path.read_bytes() for path in work.iterdir()}

    def pack(name, path, *imports):
        data = call("pack", *imports, name, path).encode()
        require(json.loads(data)["name"] == name, "packed " + name)
        out = work / (name + " pin.json")
        out.write_bytes(data)
        return "--module", out, sha256(data).hexdigest()

    leaf, parent = ("--source", layout), ("--source", rates)
    sheets = pack("Layout", layout)
    prices = pack("Rates", rates, *sheets)
    expected = None
    for index, inputs in enumerate((parent + leaf, leaf + parent, parent + sheets,
                                    sheets + parent, sheets + prices, prices + sheets)):
        selection = (*inputs, caller)
        call("check", *selection)
        require("(7 cases)" in call("test", *selection), "two libraries")
        require(call("run", *selection, data=b"13\n") == "How many labels?\nPrice 160 cents\n", "two prices")
        model = subprocess.run([kit / "libexec/Monad.Library", "console-plan", *selection], env=env,
                               cwd=project, capture_output=True, timeout=15, check=True).stdout
        folder = project / ("Chain snapshot " + str(index))
        call("build", *selection, folder)
        document = folder / "libexec/program.json"
        require(model == document.read_bytes() + b"\n", "Console plan drift")
        output = folder / "Images"
        call("compile", "--target", "cil", *selection, output)
        call("compile", "--target", "wasm", *selection, folder / "Portable")
        compiled = ((output / "GiveConsole.dll").read_bytes(), (folder / "Portable/GiveConsole.wasm").read_bytes())
        if expected is None:
            expected = compiled
        require(compiled == expected, "compiled code depended on binding order")
        shutil.rmtree(output)
        shutil.rmtree(folder / "Portable")
        if index == 2:
            shutil.copytree(folder, inbox / "Chain player folder", symlinks=True)
        if native and index in (0, 5):
            target = inbox / ("Chain sources" if index == 0 else "Chain sealed")
            require("compiled Console CIL with Native AOT" in call("native", *selection, target), "native route")
            check_direct(target)
        if native and index == 3:
            call("native", "--player", *selection, inbox / "Chain checked")
            check_image(inbox / "Chain checked", document)
        shutil.rmtree(folder)
    require(all(path.read_bytes() == data for path, data in originals.items()), "changed a project input")

    spare = work / "Extra.gv"
    spare.write_text("namespace Extra;\npublic int Spare(int n) { return n; }\n")
    call("check", *leaf, *parent, "--source", spare, caller, code=1, error="to import 'Extra'")
    call("check", *leaf, *parent, *leaf, caller, code=1, error="different")
    call("check", *parent, caller, code=1, error="Missing import")
    call("check", *sheets, *prices[:2], "0" * 64, caller, code=1, error="SHA-256")
    call("check", *parent, *leaf, project / "Price.gv", code=1, error="one library")
    spare.write_text("namespace Extra;\nread int Request(int n);\npublic int Spare(int n) { return n; }\n")
    call("run", *leaf, *parent, "--source", spare, caller, code=1, error="GV2023")
    manifest = work / "Layout.gv.json"
    manifest.write_text("{}")
    call("run", *parent, *leaf, caller, code=1, error="project file")
    manifest.write_bytes(originals[manifest])

    # Change the leaf only. Old pins still accept the original tests.
    layout.write_bytes(originals[layout].replace(b"= 12;", b"= 16;"))
    require(call("run", *leaf, *parent, caller, data=b"13\n") == "How many labels?\nPrice 80 cents\n", "revised layout")
    call("test", *leaf, *parent, caller, code=1, error="case 3")
    require("(7 cases)" in call("test", *prices, *sheets, caller), "old sealed shop")
    revised = pack("Layout", layout)
    stale = (*prices, *revised, caller)
    problem = "Stale pin for module 'Layout' imported by 'Rates'."
    call("run", *stale, data=b"13\n", code=1, error=problem)
    for action in [("build",), *(("compile", "--target", k) for k in ("cil", "wasm", "aot"))]:
        target = work / ("unpublished " + action[-1])
        call(*action, *stale, target, code=1, error=problem)
        require(not target.exists() and not list(work.glob(".give-*")), "stale publication")
    rebound = pack("Rates", rates, *revised)
    current = (*rebound, *revised, caller)
    require(call("run", *current, data=b"13\n") == "How many labels?\nPrice 80 cents\n", "new sealed shop")
    if native:
        call("native", *current, inbox / "Chain revised")
        check_direct(inbox / "Chain revised")
    print("PASS six two-library bindings, identical CIL and Wasm, changed layout, stale edge and rebind")


def relocated(call, cases, inbox, env, native):
    exercise([inbox / "Chain player folder/run"], cases, inbox, env)
    if native:
        for exe in ("Chain sources", "Chain sealed", "Chain checked"):
            exercise([inbox / exe], cases, inbox, env)
        require(call(exe=inbox / "Chain revised", cwd=inbox, data=b"13\n") ==
                "How many labels?\nPrice 80 cents\n", "relocated edited leaf")
    print("PASS transitive Console dependencies after removing kit, sources and pins, native=" + str(native))
