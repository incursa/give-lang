# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise the actual VSIX with only a private Code profile and extensions directory."""
import argparse
import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import tempfile
import zipfile

HERE = Path(__file__).resolve().parent
MAC_CODE = Path("/Applications/Visual Studio Code.app/Contents/MacOS/Code")


def verify(folder, file, timeout, trusted):
    # Load the VSIX files from outside the checkout. Discovery must rely on
    # the workspace, just as it does when the extension is installed.
    fixture = runpy.run_path(str(HERE / "run_tools.py"))
    checkout = fixture["copy_checkout"](folder / "workspace")
    (checkout / "tmp").mkdir()
    with zipfile.ZipFile(file) as archive:
        runpy.run_path(str(HERE.parent / "vsix_notices.py"))["verify"](archive)
        archive.extractall(folder / "unpacked")
    installed = folder / "unpacked/extension"
    if not fixture["SPEC"]["matches"](installed):
        raise ValueError("Expected a VSIX matching this checkout, including the bundled tools.")

    # Record build invocations and suspend a runner on a signal from the test.
    # The genuine checkout launcher, planner, runner and extension stay intact.
    shutil.copyfile(HERE / "consoleLaunch.py", folder / "consoleLaunch.py")
    dotnet = folder / "dotnet"
    dotnet.write_text("""#!/bin/sh
set -eu
cd "$GIVE_BOX"
case "$1" in
    build) echo build >> calls; echo "Unexpected build" >&2; exit 20 ;;
    */server/tools/Monad.Library.dll)
        echo plan >> calls
        # A late reply exercises retirement after the compiler finished.
        case "$2" in
            linked-trace|linked-source-trace) kind=linked ;;
            project-build-trace) kind=build ;;
            *) kind= ;;
        esac
        if [ -n "$kind" ] && [ -f "hold-$kind" ]; then
            mv "hold-$kind" "holding-$kind"
            (cd "$OLDPWD"; "$REAL_DOTNET" "$@") > "$kind-reply"
            touch "$kind-ready"
            i=0
            while [ ! -f "release-$kind" ] && [ "$i" -lt 450 ]; do i=$((i+1)); sleep .1; done
            [ -f "release-$kind" ] || exit 126
            cat "$kind-reply"
            exit 0
        fi ;;
    */server/tools/GiveLocalRequests.dll)
        case "$2" in
            --package) echo review >> calls ;;
            --editor) echo request >> calls ;;
            *) echo unexpected >> calls; exit 21 ;;
        esac ;;
    */server/tools/RecordRunner.dll)
        echo run >> calls
        if [ -f observe-console ]; then
            cd "$OLDPWD"
            exec python3 -IB "$GIVE_BOX/consoleLaunch.py" "$REAL_DOTNET" "$@"
        fi
        case "$(cat mode)" in
            wait)
                i=0
                while [ ! -f release ] && [ "$i" -lt 450 ]; do i=$((i+1)); sleep .1; done
                [ -f release ] || exit 126 ;;
            timeout) sleep 155 ;;
            fail) echo 'Fixture runner error' >&2; exit 8 ;;
        esac ;;
esac
cd "$OLDPWD"
exec "$REAL_DOTNET" "$@"
""")
    dotnet.chmod(0o700)
    (folder / "calls").touch()
    (folder / "mode").write_text("run")
    env = dict(os.environ, PATH=str(folder)+os.pathsep+os.environ["PATH"], GIVE_BOX=str(folder),
               GIVE_TRUST_CASE=str(int(trusted)), GIVE_TIMEOUT_CASE=str(int(timeout)), REAL_DOTNET=shutil.which("dotnet"))
    code = env.get("CODE") or (str(MAC_CODE) if MAC_CODE.is_file() else "code")
    # The second private process simulates a trusted fixture. The first
    # runs under Code's real default restrictions. Neither uses a live profile.
    if trusted:
        # A preexisting file association must not strand a new Give copy
        # in another language mode. Limit the conflict to the Trial files so
        # the other project files exercise the extension’s normal association.
        (checkout / ".vscode").mkdir()
        (checkout / ".vscode/settings.json").write_text(json.dumps({"files.associations": {"Trial*.gv": "plaintext"}}))
        # Observe VS Code's own automatic refreshes only in the test profile.
        profile = folder / "profile/User"
        profile.mkdir(parents=True)
        (profile / "settings.json").write_text(json.dumps({
            "editor.semanticHighlighting.enabled": True,
            "monadsharp.trace.server": {"verbosity": "verbose", "format": "json"},
            "telemetry.telemetryLevel": "off", "extensions.autoUpdate": False
        }))
        # Exercise normal extension discovery in an isolated extensions
        # directory. Only this empty test driver runs in development mode.
        meta = json.loads((installed / "package.json").read_bytes())
        (folder / "extensions").mkdir()
        installed.rename(folder / "extensions" / ("incursa.monadsharp-research-" + meta["version"]))
        driver = folder / "driver"
        driver.mkdir()
        (driver / "package.json").write_text(json.dumps(dict(name="give-editor-tests", publisher="local",
            version="0.0.1", engines={"vscode": "^1.85.0"}, main="./test.js")))
        (driver / "test.js").write_text("exports.activate = () => {};\n")
        flags = ["--disable-workspace-trust"]
    else:
        driver = installed
        flags = ["--disable-extensions"]
    result = subprocess.run([code, *flags, "--user-data-dir=" + str(folder / "profile"),
                             "--extensions-dir=" + str(folder / "extensions"),
                             "--extensionDevelopmentPath=" + str(driver),
                             "--extensionTestsPath=" + str(HERE / "packagedHost.cjs"),
                             "--skip-welcome", "--skip-release-notes", "--disable-updates", str(checkout)],
                            cwd=folder, env=env, timeout=300, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    if result.returncode or not (folder / "passed").is_file():
        print(result.stdout.decode("utf8", "replace")[-2800:])
        for log in (folder / "profile/logs").rglob("*-Give.log"):
            print(log.read_text()[-1200:])
        raise RuntimeError(f"VS Code host did not pass. Tool calls: {(folder/'calls').read_text()}")
    print((folder / "passed").read_text())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("vsix", type=Path)
    parser.add_argument("--timeout", action="store_true", help="Also wait for the two-minute runner deadline.")
    args = parser.parse_args()
    # Keep IPC socket paths short even in a deeply nested checkout.
    for trusted in (False, True):
        with tempfile.TemporaryDirectory(dir="/tmp", prefix="give-vsix.") as directory:
            verify(Path(directory).resolve(), args.vsix, args.timeout, trusted)
