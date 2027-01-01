# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise the checkout task in an isolated desktop VS Code process."""
import argparse
import errno
import os
import signal
import socket
import time
from pathlib import Path
import json
import shutil
import subprocess
import tempfile
import runpy
import zipfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
MAC_CODE = Path("/Applications/Visual Studio Code.app/Contents/MacOS/Code")


def verify_close(box, tmp):
    if not (box / "closing").is_file() or "explicit cleanup" in (box / "events").read_text():
        raise RuntimeError("Expected the isolated window to close with an active task.")
    record = json.loads((box / "closing").read_bytes())
    pid, port = record["pid"], record["port"]
    assert pid > 1 and 0 < port < 65536
    for _ in range(80):
        try:
            os.kill(pid, 0)
        except ProcessLookupError:
            break
        time.sleep(0.1)
    else:
        # Only stop our recorded task, never any PID found by port.
        command = subprocess.run(["ps", "-p", str(pid), "-o", "command="], capture_output=True, text=True)
        if "Experiments/Web/run_task.py" in command.stdout and tmp in command.stdout:
            os.kill(pid, signal.SIGTERM)
        raise RuntimeError("The local process survived the isolated window.")
    with socket.socket() as probe:
        probe.settimeout(2)
        assert probe.connect_ex(("127.0.0.1", port)) == errno.ECONNREFUSED
    print("PASS closing a private VS Code window stopped its task and listener")


def units_profile(box, driver, vsix):
    # Only the optional authoring journey needs a matching development VSIX.
    with zipfile.ZipFile(vsix) as archive:
        archive.extractall(box / "unpacked")
    extension = box / "unpacked/extension"
    if not runpy.run_path(str(HERE.parent / "run_tools.py"))["matches"](extension):
        raise ValueError("Expected a VSIX built from this checkout.")
    version = json.loads((extension / "package.json").read_bytes())["version"]
    (box / "extensions").mkdir()
    extension.rename(box / "extensions" / ("incursa.monadsharp-research-" + version))
    for file in ("linkedSession.cjs", "httpUnitsHost.cjs"):
        shutil.copyfile(HERE / file, driver / file)
    example = runpy.run_path(str(ROOT / "Experiments/Web/check.py"))["length_lesson"]()
    (box / "units.json").write_text(json.dumps(example))


def verify(box, close, idle, units):
    driver = box / "driver"
    driver.mkdir()
    # Only this disposable test extension observes its own terminal.
    # The task itself runs without the Give extension or any proposed API.
    (driver / "package.json").write_text(json.dumps(dict(
        name="give-http-check", publisher="incursa", version="0.0.1", engines={"vscode": "^1.90.0"},
        main="./index.js", enabledApiProposals=["terminalDataWriteEvent"])))
    (driver / "index.js").write_text("exports.activate = () => {};\n")
    shutil.copyfile(HERE / "httpTaskHost.cjs", driver / "httpTaskHost.cjs")
    if units:
        units_profile(box, driver, units)
    profile = box / "profile/User"
    profile.mkdir(parents=True)
    (profile / "settings.json").write_text(json.dumps({
        "telemetry.telemetryLevel": "off", "extensions.autoUpdate": False,
        "workbench.startupEditor": "none",
    }))
    (ROOT / "tmp").mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="HTTP lesson ", dir=ROOT / "tmp") as tmp:
        for example in (() if units else ("LabelStudio", "Temperature")):
            target = Path(tmp) / example
            target.mkdir()
            for file in (ROOT / "examples/learn" / example).glob("*.gv*"):
                shutil.copyfile(file, target / file.name)
        env = dict(os.environ, GIVE_TASK_EXAMPLE=tmp, GIVE_TASK_BOX=str(box), GIVE_TASK_CLOSE=str(int(close)),
                   GIVE_TASK_IDLE=str(int(idle)),
                   TMPDIR=str(box) + "/", TMP=str(box), TEMP=str(box))
        code = env.get("CODE") or (str(MAC_CODE) if MAC_CODE.is_file() else "code")
        workspace = ROOT if close else ROOT / "examples/learn/Give 101.code-workspace"
        extensions = [] if units else ["--disable-extensions"]
        result = subprocess.run([code, *extensions, "--disable-workspace-trust",
                                 "--user-data-dir=" + str(box / "profile"),
                                 "--extensions-dir=" + str(box / "extensions"),
                                 "--extensionDevelopmentPath=" + str(driver),
                                 "--enable-proposed-api=incursa.give-http-check",
                                 "--extensionTestsPath=" + str(driver / "httpTaskHost.cjs"),
                                 "--skip-welcome", "--skip-release-notes", "--disable-updates", str(workspace)],
                                cwd=box, env=env, timeout=240, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        if idle and (box / "closing").is_file():
            if not (box / "idle").is_file():
                raise RuntimeError("Missing independent request after idle.")
            print("PASS natural idle close, no typed request, independent HTTP still works")
        if close and (box / "closing").is_file():
            verify_close(box, tmp)
            return
        if result.returncode or not (box / "passed").is_file():
            print(result.stdout.decode("utf8", "replace")[-2500:])
            raise RuntimeError("The isolated Give HTTP task checks failed.")
        print((box / "passed").read_text())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--close", action="store_true", help="Close a private window with the service running.")
    parser.add_argument("--idle", action="store_true", help="Also wait for a real keep-alive expiry before closing.")
    parser.add_argument("--units", type=Path, metavar="VSIX", help="Create two projects and replay a failed input.")
    args = parser.parse_args()
    if args.units and args.close:
        parser.error("--units and --close are separate journeys")
    if args.idle and not args.close:
        parser.error("--idle requires --close")
    # macOS Unix domain sockets need a short, private profile path.
    folder = Path(tempfile.mkdtemp(prefix="give-task.", dir="/tmp")).resolve()
    print("Private VS Code task profile:", folder, flush=True)
    try:
        verify(folder, args.close, args.idle, args.units)
    except BaseException:
        print("Private test diagnostics:", folder)
        raise
    else:
        shutil.rmtree(folder)
