# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise the selected two-file application and both handoffs."""
from hashlib import sha256
import json
import shutil
import subprocess

from console_checks import check_direct, check_image, exercise, require


def prepare(call, kit, project, inbox, env, native):
    example = project / "Split desk ☕"
    shutil.copytree(kit / "Split", example)
    rates, app = example / "Rates.gv", example / "Kiosk.gv"
    pair = ("--source", rates, app)
    cases = json.loads((example / "Kiosk.gv.tests.json").read_bytes())["cases"]
    require(len(cases) == 7, cases)
    give = kit / "give"
    call("check", *pair)
    require("(7 cases)" in call("test", *pair), "caller tests")
    exercise([give, "run", *pair], cases, project, env)
    portable = (("cil", "dotnet", "GiveConsole.dll", "Shop images"),
                ("wasm", "node", "GiveConsole.mjs", "Shop WebAssembly"))
    for target, launcher, binary, folder in portable:
        call("compile", "--target", target, *pair, folder)
        shutil.copytree(project / folder, inbox / folder)

    # Only the command-line final newline differs from the checked package.
    reference = subprocess.run([kit / "libexec/Monad.Library", "console-plan", *pair],
                               env=env, cwd=project, capture_output=True, timeout=15, check=True).stdout
    folder, exe = project / "Split folder", project / "Split shop"
    call("build", *pair, folder)
    plan = folder / "libexec/program.json"
    require(reference == plan.read_bytes() + b"\n", "different Console package")
    call("build", *pair, folder, code=1, error="new directory")
    shutil.copytree(folder, inbox / folder.name, symlinks=True)
    if native:
        note = call("native", *pair, exe)
        require("compiled Console CIL with Native AOT" in note, note)
        check_direct(exe)
        call("native", "--player", *pair, "Split player")
        check_image(project / "Split player", plan)
        shutil.copy2(project / "Split player", inbox / "Split player")
        # Relocate a separately requested AOT compilation.
        call("compile", "--target", "aot", *pair, project / "Export")
        check_direct(project / "Export/GiveApp")
        shutil.copy2(project / "Export/GiveApp", inbox / "From CIL")
        call("native", *pair, exe, code=1, error="new file")
        shutil.copy2(exe, inbox / exe.name)

    for target, folder, filename in (("cil", "Shop images", "GiveConsole.dll"),
                                     ("wasm", "Shop WebAssembly", "GiveConsole.wasm"),
                                     ("aot", "Export", "GiveApp")):
        if not native and target == "aot":
            continue
        built = project / folder
        manifest = json.loads((built / "api.json").read_bytes())
        require(manifest["schema"] == "give.compilation.v1" and manifest["target"] == target and
                manifest["program"] == "console" and manifest["file"] == filename and
                manifest["planSha256"] == sha256(reference).hexdigest() and
                manifest["imageSha256"] == sha256((built / filename).read_bytes()).hexdigest() and
                manifest["cilSha256"] == (None if target == "wasm" else
                   sha256((project / "Shop images/GiveConsole.dll").read_bytes()).hexdigest()), manifest)
        original = (built / "api.json").read_bytes()
        call("compile", "--target", target, *pair, built, code=1, error="new directory")
        require((built / "api.json").read_bytes() == original, "overwrote an existing output")
    # Supplying a valid project for the same library can't change the plan.
    def manifest(file):
        file.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=file.name)))

    manifest(rates)
    call("compile", "--target", "cil", *pair, "With project images")
    require((project / "With project images/GiveConsole.dll").read_bytes() == (project / "Shop images/GiveConsole.dll").read_bytes(),
            "Optional project changed the code")
    old = rates.read_text()
    rates.write_text(old.replace("= 80;", "= 90;"))
    call("compile", "--target", "cil", *pair, "Edited images")
    require((project / "Edited images/GiveConsole.dll").read_bytes() != (project / "Shop images/GiveConsole.dll").read_bytes(),
            "Price edit left stale code")
    call("compile", "--target", "wasm", *pair, "Edited Wasm")
    for folder, host, binary in (("Edited images", "dotnet", "GiveConsole.dll"),
                                 ("Edited Wasm", "node", "GiveConsole.mjs")):
        output = subprocess.check_output([shutil.which(host) or host, project / folder / binary],
                                         input=b"13\n", cwd=project, env=env, timeout=15)
        require(output == b"How many labels?\nPrice 180 cents\n", (folder, output))
    call("test", *pair, code=1, error="case 2: Expected stdout")
    revised = "How many labels?\nPrice 180 cents\n"
    require(call("run", *pair, data=b"13\n") == revised, "stale rate")
    call("build", *pair, "Repriced")
    shutil.copytree(project / "Repriced", inbox / "Repriced", symlinks=True)
    if native:
        call("native", *pair, "Repriced shop")
        check_direct(project / "Repriced shop")
        call("native", "--player", *pair, "Repriced player")
        check_image(project / "Repriced player", project / "Repriced/libexec/program.json")
        shutil.copy2(project / "Repriced shop", inbox / "Repriced shop")
    rates.write_text(old)
    require("7 cases" in call("test", *pair), "restored library")

    call("run", *pair, "13", code=1, error="no arguments")
    call("run", *pair, "13", "14", code=2, error="give run")
    call("test", *pair, "extra", code=2, error="give test")
    call("build", *pair, code=2, error="give build")
    call("check", "--source", app, app, code=1, error="different")
    call("check", "--source", rates, project / "Hello.gv", code=1, error="to import")
    if native:
        call("native", *pair, code=1, error="Usage")
    rejected = project / "Rejected"
    for bad in ("read int Fetch(int n);", "ordered audit int Save(int n);", "import Give.Console;"):
        rates.write_text(old.replace("namespace Rates;", "namespace Rates; " + bad))
        call("run", *pair, code=1, error="GV2023")
    call("build", *pair, rejected, code=1, error="GV2023")
    if native:
        call("native", *pair, rejected, code=1, error="GV2023")
    call("compile", "--target", "cil", *pair, rejected, code=1, error="GV2023")
    require(not rejected.exists() and not list(project.glob(".give-*")), "failed publication")
    rates.write_text(old)
    rates.with_suffix(".gv.json").write_text("{}")
    call("test", *pair, code=1, error="Rates.gv.json")
    manifest(rates)
    app.with_suffix(".gv.json").unlink()
    call("run", *pair, code=1, error="Kiosk.gv.json")

    # Identical basenames still identify separate documents. An integer
    # parameter belongs to the caller, never to the library or its tests.
    first, second = example / "a/Main.gv", example / "b/Main.gv"
    for path in (first, second):
        path.parent.mkdir()
        manifest(path)
    first.write_text(old)
    integer = '''namespace Order;
import Rates;
import Give.Console;
public int main(int n) {
    Console.WriteLine(FormatInt(Price(n)));
    return 0;
}
'''
    second.write_text(integer)
    same = ("--source", first, second)
    require(call("run", *same, "13") == "160\n", "integer route")
    require(call("run", *same, "-", data=b"13\n") == "160\n", "integer pipe")
    call("run", *same, code=1, error="integer")
    call("run", *same, "invalid", code=1, error="decimal")
    second.write_text(integer.replace("Price(n)", "Unknown(n)"))
    call("run", *same, "13", code=1, error=f"Caller {second}(5,")
    first.write_text(old.replace("= 80;", "= ;"))
    second.write_text(integer)
    call("run", *same, "13", code=1, error=f"Library {first}(4,")
    return cases


def relocated(call, cases, inbox, env, native):
    exercise([inbox / "Split folder/run"], cases, inbox, env)
    for host, binary in (("dotnet", "Shop images/GiveConsole.dll"), ("node", "Shop WebAssembly/GiveConsole.mjs")):
        exercise([shutil.which(host) or host, inbox / binary], cases, inbox, env)
    if native:
        exercise([inbox / "Split shop"], cases, inbox, env)
        exercise([inbox / "Split player"], cases, inbox, env)
        exercise([inbox / "From CIL"], cases, inbox, env)
    for path in (["Repriced/run", "Repriced shop"] if native else ["Repriced/run"]):
        require(call(exe=inbox / path, cwd=inbox, data=b"13\n") == "How many labels?\nPrice 180 cents\n", path)
    print("PASS saved library, seven split cases on each route, identity, refusal and repricing, native=" + str(native))
