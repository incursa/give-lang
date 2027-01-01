# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Open a single local folder with a private Give editor and HTTP debugger on macOS."""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
import zipfile

HERE = Path(__file__).resolve().parent
CODE = Path("/Applications/Visual Studio Code.app/Contents/MacOS/Code")


def prepare(box, folder, archive, expected):
    # The caller explicitly chooses the folder. The editor and its
    # compiler always come from this kit, never from the folder.
    runtime = shutil.which("dotnet")
    if not runtime:
        raise ValueError("Install the .NET 10 runtime or SDK and put dotnet on PATH.")
    runtime = Path(runtime).resolve(strict=True)
    root = folder.expanduser().resolve()
    if (box.is_relative_to(root) or archive.resolve().is_relative_to(root)
            or runtime.is_relative_to(root) or CODE.resolve().is_relative_to(root)):
        raise ValueError("Choose a project folder separate from the tools and the private profile.")
    if not CODE.is_file():
        raise ValueError("Expected Visual Studio Code in /Applications.")
    if not archive.is_file() or archive.is_symlink():
        raise ValueError("Keep the verified Give.vsix beside the launcher.")
    with archive.open("rb") as file:
        if sha256(file.read()).hexdigest() != expected:
            raise ValueError("The Give package does not match its SHA-256 digest.")
        file.seek(0)
        with zipfile.ZipFile(file) as package:
            package.extractall(box / "kit")
    extension = box / "kit/extension"
    meta = json.loads((extension / "package.json").read_bytes())
    if (meta["publisher"] != "incursa" or meta["name"] != "monadsharp-research"
            or not (extension / "folderSession.js").is_file()
            or not (extension / "server/tools/Monad.Library.dll").is_file()
            or not (extension / "server/tools/GiveHttpDebug.dll").is_file()
            or not (extension / "server/tools/GiveLocalRequests.dll").is_file()
            or not (extension / "boundCases.js").is_file()
            or not (extension / "httpDebug.js").is_file()):
        raise ValueError("Expected a Give Local Folder package.")
    version = meta["version"]
    if not all(part.isdecimal() for part in version.split(".")):
        raise ValueError("Unexpected extension version.")
    root.mkdir(exist_ok=True)
    if not root.is_dir() or root.resolve() != root:
        raise ValueError("Choose a local project directory.")
    (extension / "give-folder.json").write_text(json.dumps({
        "schema": "give.folder.v1", "root": str(root), "runtime": str(runtime)
    }))
    extensions = box / "extensions"
    extensions.mkdir()
    extension.rename(extensions / ("incursa.monadsharp-research-" + version))
    profile = box / "profile"
    (profile / "User").mkdir(parents=True)
    (profile / "User/settings.json").write_text(json.dumps({
        "extensions.autoUpdate": False, "extensions.autoCheckUpdates": False,
        "telemetry.telemetryLevel": "off", "workbench.startupEditor": "none",
        "files.associations": {"*.gv": "monadsharp"}, "task.allowAutomaticTasks": "off",
        "security.workspace.trust.enabled": True,
    }))
    print(f"Give Local Folder · {root}\nCompiler from {archive}\nSHA-256 {expected}\nRuntime {runtime}", flush=True)
    return [str(CODE), "--new-window", "--user-data-dir=" + str(profile), "--extensions-dir=" + str(extensions),
            "--skip-welcome", "--skip-release-notes", "--disable-updates", str(root)]


def environment(box):
    return dict(os.environ, TMPDIR=str(box) + "/", TEMP=str(box), TMP=str(box), DOTNET_PROCESSOR_COUNT="1")


PICK = """try
    return POSIX path of (choose folder with prompt "Choose a Give project folder or click New Folder.")
on error number -128
    return ""
end try"""


def choose_folder():
    pick = subprocess.run(["/usr/bin/osascript", "-e", PICK], capture_output=True,
                          encoding="utf-8", cwd="/")
    if pick.returncode:
        raise ValueError(pick.stderr.strip() or "Could not open the macOS folder picker.")
    path = pick.stdout.removesuffix("\n")
    if not path:
        return None
    if not Path(path).is_absolute():
        raise ValueError("Choose a local folder.")
    return Path(path)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", nargs="?", type=Path,
                        help="Existing folder or new folder in an existing directory. Omit to choose on macOS.")
    args = parser.parse_args()
    try:
        folder = args.folder if args.folder is not None else choose_folder()
        if folder is None:
            return 0
        digest = (HERE / "Give.vsix.sha256").read_text(encoding="ascii").strip()
        # Code needs a short path for its local sockets. It can stay open
        # after its last window closes on macOS. Let the user quit it.
        with TemporaryDirectory(prefix="give-r.", dir="/tmp") as temp:
            box = Path(temp).resolve()
            command = prepare(box, folder, HERE / "Give.vsix", digest)
            print("Keep this terminal open. Save your files before quitting the private VS Code app with ⌘Q.", flush=True)
            with subprocess.Popen(command, env=environment(box), cwd=box, start_new_session=True) as code:
                while True:
                    try:
                        return code.wait()
                    except KeyboardInterrupt:
                        print("Save any changes and quit the private VS Code app with ⌘Q to finish.", flush=True)
    except (OSError, ValueError, zipfile.BadZipFile) as exc:
        parser.exit(1, f"Could not open Give Local Folder. {exc}\n")


if __name__ == "__main__":
    sys.exit(main())
