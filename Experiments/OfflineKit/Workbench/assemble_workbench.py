# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build a local Apple silicon Give workbench from verified release inputs."""
from __future__ import annotations

import argparse
import base64
from hashlib import sha256
import html
import json
import os
from pathlib import Path
import re
import runpy
import shutil
import subprocess
import tempfile
from zipfile import ZipFile

ASSETS = Path(__file__).resolve().parent / "assets"

def check(condition, message):
    if not condition:
        raise ValueError(message)

def replace(text, **values):
    for key, value in values.items():
        token = "__" + key + "__"
        check(token in text, f"Expected {token}")
        text = text.replace(token, value)
    return text

def rewrite(text, before, after):
    check(before in text, f"Missing guide text {before}")
    return text.replace(before, after)

def save(file, text, executable=False):
    file.write_text(text.rstrip() + "\n", encoding="utf-8")
    file.chmod(0o755 if executable else 0o644)

def file_hash(file):
    return sha256(file.read_bytes()).hexdigest()

def run(command, **opts):
    try:
        return subprocess.run([str(c) for c in command], capture_output=True, check=True, timeout=60, **opts).stdout
    except subprocess.CalledProcessError as exc:
        reason = exc.stderr if isinstance(exc.stderr, str) else exc.stderr.decode(errors="replace")
        raise RuntimeError(f"{command[0]} exited with {exc.returncode}. {reason.strip()}") from exc

def validate_kit(kit, editor, vsix, expected):
    runpy.run_path(str(editor.parent / "OfflineKit/assemble.py"))["check_notices"](kit, native=True)
    check(file_hash(vsix) == expected, "Use the reviewed offline VSIX for this build")
    with ZipFile(vsix) as archive:
        names = archive.namelist()
        check(len(names) == len(set(names)) and all(not Path(n).is_absolute() and ".." not in Path(n).parts
                and "\\" not in n for n in names), "Unexpected VSIX member")
        for item in archive.infolist():
            check((item.external_attr >> 16) & 0o170000 != 0o120000, "Unexpected linked VSIX member")
        runpy.run_path(str(editor / "vsix_notices.py"))["verify"](archive)
        meta = json.loads(archive.read("extension/package.json"))
        check(meta["name"] == "monadsharp-research" and meta["publisher"] == "incursa"
              and re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", meta["version"]), "Incompatible extension")
        for command in ("folderSession.js", "httpDebug.js", "boundCases.js", "server/Monad.LanguageServer.dll",
                        "server/tools/Monad.Library.dll", "server/tools/GiveHttpDebug.dll"):
            check("extension/" + command in names, "Missing " + command)
        check("extension/give-folder.json" not in names, "Preselected folder in VSIX")
        for name in ["Monad.Compiler.dll", "Monad.MapExecution.dll", "Monad.Computation.dll", "Monad.Runtime.dll"]:
            local = (kit / "libexec" / name).read_bytes()
            check(archive.read("extension/server/tools/" + name) == local, "Mismatched compiler or runtime " + name)
        # The language server carries its own symbol paths. Keep its pinned build intact.
        # The folder execution tools and CLI must have identical core payloads.
        stamp = json.loads(archive.read("extension/server/tools/give-tools.json"))
        tools = runpy.run_path(str(editor / "run_tools.py"))["TOOLS"]
        payload = sorted((name, sha256(archive.read("extension/server/tools/" + name)).hexdigest()) for name in tools)
        check(sha256(json.dumps(payload, separators=(",", ":")).encode()).hexdigest() == stamp["payload"],
              "Damaged execution tool payload")
        check(stamp["schema"] == "give.editor-tools.v1" and stamp["version"] == meta["version"], "Tool stamp")
        check(all(archive.read("extension/" + file.name) == file.read_bytes()
                  for file in (editor / "client").glob("*.js")), "Client sources differ from the VSIX")
    return meta["version"], stamp

def add_host(kit, net):
    lib = kit / "libexec"
    runtime = kit / "editor/runtime"
    spec = json.loads((lib / "give.runtimeconfig.json").read_bytes())
    framework, = spec["runtimeOptions"]["includedFrameworks"]
    version = framework["version"]
    check(framework["name"] == "Microsoft.NETCore.App" and re.fullmatch(r"10\.0\.[0-9]+", version), "Expected .NET 10")
    core = net / "shared/Microsoft.NETCore.App" / version
    core_files = sorted(core.glob("*.dll"))
    check(len(core_files) > 100 and all(file_hash(f) == file_hash(lib / f.name) for f in core_files),
          "Runtime assemblies differ. Use the matching Microsoft distribution.")
    for name in (".version", "Microsoft.NETCore.App.deps.json", "Microsoft.NETCore.App.runtimeconfig.json"):
        check(not (lib / name).exists(), "Unexpected runtime metadata")
        shutil.copy2(core / name, lib)
    (runtime / "shared/Microsoft.NETCore.App").mkdir(parents=True)
    (runtime / "shared/Microsoft.NETCore.App" / version).symlink_to("../../../../libexec", target_is_directory=True)
    for name in ("dotnet", "LICENSE.txt", "ThirdPartyNotices.txt", f"host/fxr/{version}/libhostfxr.dylib"):
        (runtime / name).parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(net / name, runtime / name)
    asp = Path("shared/Microsoft.AspNetCore.App") / version
    shutil.copytree(net / asp, runtime / asp)
    for file in [runtime / "dotnet", *runtime.rglob("*.dylib")]:
        deps = run(["/usr/bin/otool", "-L", file], text=True).splitlines()[1:]
        check(deps and all(s.split()[0].startswith(("/System/Library/", "/usr/lib/"))
                          or s.split()[0] == "@rpath/" + file.name for s in deps), "Non-system dependency " + file.name)
    return version

def browser_page(name, **values):
    host = (ASSETS / "numeric.js").read_text(encoding="utf-8")
    return replace((ASSETS / (name + ".in")).read_text(encoding="utf-8"), NUMERIC_HOST=host, **values)

def browser(kit, scratch):
    mini = {"PATH": "/usr/bin:/bin:/usr/sbin:/sbin", "HOME": str(scratch), "TMPDIR": str(scratch),
            "DOTNET_PROCESSOR_COUNT": "1", "DOTNET_EnableDiagnostics": "0"}
    target = scratch / "export"
    run([kit / "give", "targets", "--source", "Length.gv", "Bench.gv", target],
        cwd=kit / "Units", env=mini, stdin=subprocess.DEVNULL)
    api = json.loads((target / "api.json").read_bytes())
    wasm = target / "GiveNumeric.wasm"
    check(api["schema"] == "give.numeric.v1" and api["input"] == api["output"] == "int"
          and api["leaves"] == ["int"] and api["wasmExport"] == "run"
          and api["wasmSha256"] == file_hash(wasm)
          and api["assemblySha256"] == file_hash(target / "GiveNumeric.dll"), "Wrong units export")
    save(kit / "Run in Browser.html", browser_page("Run in Browser.html",
            PLAN=api["planSha256"], DIGEST=api["wasmSha256"], WASM=base64.b64encode(wasm.read_bytes()).decode("ascii")))
    return api

def shop(kit, scratch):
    """Build each requested target from the exact sample pair."""
    example = kit / "Shop builds"
    example.mkdir()
    pair = ["--source", "Rates.gv", "Kiosk.gv"]
    env = {"PATH": "/usr/bin:/bin:/usr/sbin:/sbin", "HOME": str(scratch), "TMPDIR": str(scratch),
           "DOTNET_PROCESSOR_COUNT": "1", "DOTNET_EnableDiagnostics": "0"}
    builds = {}
    for target, filename in (("cil", "GiveConsole.dll"), ("wasm", "GiveConsole.wasm"), ("aot", "GiveApp")):
        folder = example / target
        run([kit / "give", "compile", "--target", target, *pair, folder], cwd=kit / "Split", env=env)
        api = json.loads((folder / "api.json").read_bytes())
        check(api["schema"] == "give.compilation.v1" and api["program"] == "console" and
              api["target"] == target and api["file"] == filename and
              api["imageSha256"] == file_hash(folder / filename), f"Unexpected {target} shop image")
        builds[target] = api
    check(len({m["planSha256"] for m in builds.values()}) == 1 and
          builds["aot"]["cilSha256"] == builds["cil"]["imageSha256"],
          "The three programs must use the same plan and AOT must consume the emitted CIL")
    app = example / "aot/GiveApp"
    metadata = run(["/usr/bin/otool", "-l", app])
    imports = run(["/usr/bin/otool", "-L", app]).splitlines()[1:]
    check(b"__give_plan" not in metadata and b"LC_RPATH" not in metadata and imports and
          all(item.strip().startswith((b"/usr/lib/", b"/System/Library/")) for item in imports),
          "Unexpected print shop dependencies")
    check(run([app], cwd=scratch, env=env, input=b"13\n") == b"How many labels?\nPrice 160 cents\n",
          "Incorrect standalone price")


def prices(kit, scratch):
    """Compile two editable copies of the ordinary library using the packaged CLI."""
    work = scratch / "quote"
    shutil.copytree(kit / "Split", work)
    env = {"PATH":"/usr/bin:/bin:/usr/sbin:/sbin", "TMPDIR":str(scratch), "HOME":str(scratch),
           "DOTNET_PROCESSOR_COUNT":"1", "DOTNET_EnableDiagnostics":"0"}
    library = work / "Rates.gv"
    source = library.read_text(encoding="utf-8")
    check(source.count("CentsPerSheet = 80;")==1 and source.count("80")==1, "Expected price lesson")
    values = dict(CALLER=html.escape((work / "Estimate.gv").read_text(encoding="utf-8").strip()),
                  LIBRARY=html.escape(source.strip()).replace("80","<mark>80</mark>"))
    for prefix,price in (("OLD",80),("NEW",90)):
        library.write_text(source.replace("80",str(price)),encoding="utf-8")
        run([kit / "give", "targets", "--source", "Rates.gv", "Estimate.gv", prefix],
            cwd=work,env=env,stdin=subprocess.DEVNULL)
        api = json.loads((work / prefix / "api.json").read_bytes())
        wasm = work / prefix / "GiveNumeric.wasm"
        check(api["schema"]=="give.numeric.v1" and api["leaves"]==["int"] and api["wasmExport"]=="run"
              and api["input"]==api["output"]=="int" and api["wasmSha256"]==file_hash(wasm), "Wrong price module")
        values[prefix+"_HASH"]=file_hash(wasm)
        values[prefix+"_WASM"]=base64.b64encode(wasm.read_bytes()).decode("ascii")
    check(values["OLD_HASH"]!=values["NEW_HASH"], "Price changed without changing the executable")
    save(kit / "Compare prices.html", browser_page("Compare prices.html", **values))


def guides(kit, editor, version, vsix, api):
    cli = (kit / "Start.md").read_text()
    cli = rewrite(cli, "**Give Native**", "**Give for Mac**")
    cli = rewrite(cli, "The optional Give Native kit can also produce a directly runnable file.",
                  "Use the bundled native tools for a directly runnable file. See [Native.md](Native.md).")
    cli = cli.replace("For optional single-file output, see [Native.md](Native.md).\n\n", "")
    save(kit / "CLI.md", cli)
    native = (kit / "Native.md").read_text()
    native = rewrite(native, "Start.md", "CLI.md")
    native = native.replace("This is the optional Apple silicon kit. It already contains the regular Give\ntools. ", "This kit includes the native tools for Apple silicon. ")
    save(kit / "Native.md", native)
    lessons = runpy.run_path(str(editor / "folder_kit.py"))
    for relative, data in lessons["workbench_examples"]().items():
        target = kit / relative
        target.parent.mkdir(exist_ok=True)
        target.write_bytes(data)
    exercise = lessons["GUIDE"].read_text().split("\n## Use the checkout task\n")[0]
    check(exercise.count("```gv\n") == 2, "Wrong units exercise")
    save(kit / "Units.md", (ASSETS / "Units-head.md.in").read_text().rstrip() + "\n\n## Write two files" +
         exercise.split("## Write two files", 1)[1])
    inventory = (editor / "Inventory.md").read_text()
    start = inventory.index("Use the **Give Workbench**")
    end = inventory.index("## Try a bin")
    intro = ("Copy **Inventory** outside this kit. Double-click **Open Give.command**, choose that copy and "
             "trust it if you control the files. Keep the launching terminal open. This uses a private VS Code "
             "window and the tools supplied here.\n\n")
    inventory = inventory[:start] + intro + inventory[end:]
    inventory = inventory.replace("Use the Workbench build that includes input replay. ", "")
    save(kit / "Inventory.md", rewrite(inventory, "**Start.md**", "[the units lesson](Units.md)"))
    save(kit / "Start.md", (ASSETS / "Start.md.in").read_text())
    save(kit / "Checks.md", replace((ASSETS / "Checks.md.in").read_text(), VERSION=version,
            VSIX=file_hash(vsix), PLAN=api["planSha256"], WASM=api["wasmSha256"]))
    for name in ("Try the shop.command", "Check this Mac.command"):
        save(kit / name, (ASSETS / name).read_text(), True)
    # Keep template projects out of the source checkout's runnable manifest list.
    for folder, files in [("Split", ["Estimate.gv", "Estimate.gv.json", "Estimate.gv.tests.json", "Rates.gv.json"]),
                          ("DayPass", ["DayPass.gv", "DayPass.gv.json", "DayPass.gv.tests.json"])]:
        if folder == "DayPass":
            (kit / folder).mkdir()
        for filename in files:
            source = filename + ".in" if filename.endswith(".gv.json") else filename
            output = kit / folder / filename
            check(not output.exists(), f"Preview file already present at {output}")
            shutil.copy2(ASSETS / folder / source, output)
    for name in ("Shop.md", "Write Give.md"):
        save(kit / name, (ASSETS / (name + ".in")).read_text())
    (kit / "Invoice").mkdir()
    for name in ("Invoice.gv", "Invoice.gv.json", "Invoice.gv.tests.json"):
        shutil.copy2(editor.parents[1] / "examples/invoice" / name, kit / "Invoice" / name)

def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("checkout", type=Path)
    ap.add_argument("native", type=Path, help="Trusted extracted Give Native directory")
    ap.add_argument("vsix", type=Path, help="Trusted matching Give extension")
    ap.add_argument("destination", type=Path, help="New folder for the bundle and ZIP")
    ap.add_argument("--dotnet", type=Path, default=Path("/usr/local/share/dotnet"))
    ap.add_argument("--vsix-sha256", required=True,
                    help="Full SHA-256 of a separately verified editor package")
    args = ap.parse_args()
    out = args.destination.absolute()
    editor = args.checkout.resolve() / "Experiments/Editor"
    vsix = args.vsix.resolve(strict=True)
    native = args.native.resolve(strict=True)
    check(not out.resolve().is_relative_to(native) and not os.path.lexists(out) and out.parent.is_dir(),
          "Choose a new output folder")
    check(all((native / f).is_file() for f in ("native-tools/compile", "Kiosk/Kiosk.gv",
              "Split/Rates.gv", "Split/Kiosk.gv", "Split/Kiosk.gv.json", "Split/Kiosk.gv.tests.json"))
          and not any(f.is_symlink() for f in native.rglob("*")),
          "Expected an unpacked Give Native kit with the shared Console library and no links")
    extension, stamp = validate_kit(native, editor, vsix, args.vsix_sha256)
    with tempfile.TemporaryDirectory(dir=out.parent, prefix=".give-stage.") as working:
        stage = Path(working)
        product = stage / "result"
        kit = product / "Give for Mac"
        shutil.copytree(native, kit)
        (kit / "editor").mkdir()
        shutil.copy2(vsix, kit / "editor/Give.vsix")
        launcher = replace((ASSETS / "Open Give.command.in").read_text(), SHA256=file_hash(vsix), VERSION=extension)
        save(kit / "Open Give.command", launcher, True)
        version = add_host(kit, args.dotnet.resolve())
        runpy.run_path(str(editor.parent / "OfflineKit/assemble.py"))["check_notices"](kit, workbench=True)
        api = browser(kit, stage)
        guides(kit, editor, version, vsix, api)
        shop(kit, stage)
        prices(kit, stage)
        archive = kit.with_suffix(".zip")
        run(["/usr/bin/ditto", "-c", "-k", "--norsrc", "--keepParent", kit, archive])
        save(product / "SHA256SUMS", file_hash(archive) + "  " + archive.name)
        print("Editor", stamp["source"], "Units", api["planSha256"])
        print("Archive", archive.stat().st_size, file_hash(archive))
        product.rename(out)

if __name__ == "__main__":
    main()
