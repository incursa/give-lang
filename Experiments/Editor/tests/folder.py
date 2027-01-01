# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise real Give Folder Replay with an empty workspace and a private editor."""
import argparse
import hashlib
import json
from pathlib import Path
import runpy
import shutil
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
EDITOR = HERE.parent
ROOT = EDITOR.parents[1]
OPEN = runpy.run_path(str(EDITOR / "open_folder.py"))
HTTP = runpy.run_path(str(ROOT / "Experiments/Web/check.py"))


def verify_close(command, box):
    # An independent client stays alive when the editor closes. No testing
    # extension calls Stop or shares a socket with this client.
    import http.client
    import select
    import socket
    import time
    from urllib.parse import urlsplit

    (box / "closing-test").touch()
    settings = box / "profile/User/settings.json"
    settings.write_text(json.dumps({**json.loads(settings.read_text()), "debug.confirmOnExit": "never"}))
    with (box / "code.log").open("wb") as log, subprocess.Popen(
            command, cwd=box, env=OPEN["environment"](box), stdout=log, stderr=subprocess.STDOUT) as code:
        def wait_for(name):
            for _ in range(400):
                if (box / name).is_file():
                    return (box / name).read_text()
                if code.poll() is not None:
                    break
                time.sleep(0.05)
            raise RuntimeError(f"Missing {name} during window exit")
        try:
            url = urlsplit(wait_for("listen"))
            assert url.scheme == "http" and url.hostname == "127.0.0.1" and url.port
            client = http.client.HTTPConnection(url.hostname, url.port, timeout=12)
            try:
                client.request("POST", "/run", b'{"input":12}', {"Content-Type": "application/json"})
                assert wait_for("held") == "Copy"
                assert not select.select([client.sock], [], [], 0)[0]
                (box / "confirmed").touch()
                assert wait_for("closing") == "held"
                try:
                    assert client.getresponse().status == 503
                except (http.client.RemoteDisconnected, ConnectionResetError):
                    pass
            finally:
                client.close()
            code.wait(timeout=25)
            history = (box / "events").read_text()
            assert "explicit cleanup" not in history, history
            with socket.socket() as probe:
                probe.settimeout(1)
                assert probe.connect_ex((url.hostname, url.port)) != 0
            print(history, end="")
            print("PASS closing the isolated window canceled an external held POST and closed its listener")
        finally:
            if code.poll() is None:
                code.terminate()
                try:
                    code.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    code.kill()
                    code.wait()


def verify(box, vsix, trusted, live_only, close, inventory=False):
    if live_only:
        (box / "live-only").touch()
    root = box / "Empty room 📐"
    digest = hashlib.sha256(vsix.read_bytes()).hexdigest()
    if trusted:
        root.mkdir()
        (box / "trusted").touch()
    command = OPEN["prepare"](box, root, vsix, digest)
    assert "--disable-workspace-trust" not in command and command[-1] == str(root)
    assert root.is_dir() and not list(root.iterdir())
    extension, = (box / "extensions").iterdir()
    assert runpy.run_path(str(EDITOR / "run_tools.py"))["matches"](extension)
    driver = box / "driver"
    driver.mkdir()
    (driver / "package.json").write_text(json.dumps(dict(name="check-folder", publisher="local",
        version="0.0.1", main="./index.js", engines={"vscode": "^1.90.0"})))
    (driver / "index.js").write_text("exports.activate = () => {};\n")
    for file in ("folderHost.cjs", "linkedSession.cjs", "liveHttpHost.cjs", "httpClient.cjs"):
        shutil.copyfile(HERE / file, driver / file)
    library, caller, cases = HTTP["length_lesson"]()
    (box / "lesson.json").write_text(json.dumps([library, caller, cases]))
    if inventory:
        shutil.copyfile(HERE / "inventoryHost.cjs", driver / "inventoryHost.cjs")
        # Reuse exactly the distributed files. VS Code creates and checks
        # the adjacent manifests in the new folder.
        inputs = runpy.run_path(str(EDITOR / "folder_kit.py"))["workbench_examples"]()
        suite = {name.removeprefix("Inventory/"): data.decode("utf-8")
                 for name, data in inputs.items() if name.endswith((".gv", ".gv.tests.json"))}
        assert len(suite) == 12
        for name in ("Buckets.gv", "buckets/Sorter.gv", "buckets/Sorter.gv.tests.json"):
            file = ROOT / "examples" / "collections" / name
            suite["Queues/" + file.name] = file.read_text(encoding="utf-8")
        (box / "inventory.json").write_text(json.dumps(suite))
    # Only the automated trusted fixture opts out of the interactive trust prompt.
    flags = ["--disable-workspace-trust"] if trusted else []
    command[1:1] = flags + ["--extensionDevelopmentPath=" + str(driver),
                            "--extensionTestsPath=" + str(driver / "folderHost.cjs")]
    if close:
        return verify_close(command, box)
    result = subprocess.run(command, cwd=box, env=OPEN["environment"](box),
                            timeout=130, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    events = box / "events"
    history = events.read_text() if events.exists() else ""
    print(history, end="")
    if result.returncode or "PASS " not in history:
        print(result.stdout.decode("utf-8", "replace")[-1900:])
        raise RuntimeError("Folder replay did not complete.")
    if not trusted:
        return
    if inventory:
        assert "PASS typed inventory" in history and not (root / "invoked").exists()
        for name, source in suite.items():
            assert (root / name).read_text(encoding="utf-8") == source, name
        return
    assert (root / "Length.gv").read_text() == library and (root / "Bench.gv").read_text() == caller
    assert not (root / "invoked").exists()
    if live_only:
        return
    captures = json.loads((box / "captures.json").read_bytes())
    assert [c["n"] for c in captures] == [12, 8454661, 12]
    # Use the checkout launcher explicitly, after the editor process exits.
    # Send requests to this deployment only. No debugger is watching it.
    subprocess.run([ROOT / "give", "publish-http", "--source", "Length.gv", "Bench.gv", "service"],
                   cwd=root, stdin=subprocess.DEVNULL, check=True, timeout=150)
    plan = json.loads((root / "service/api.json").read_bytes())["planSha256"]
    with HTTP["serving"](root / "service") as client:
        for item in captures:
            assert item["plan"] == plan
            payload = json.dumps({"input": item["n"]}).encode()
            if item["value"] == "Overflow":
                assert HTTP["request"](client, payload, status=422) == {"success": False, "failure": "Overflow"}
            else:
                assert HTTP["request"](client, payload) == {"success": True, "result": int(item["value"])}
    print("PASS identical HTTP plan, 3048, Overflow and recovery after closing the editor")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("vsix", type=Path)
    parser.add_argument("--trusted-only", action="store_true")
    parser.add_argument("--live-only", action="store_true")
    parser.add_argument("--inventory-only", action="store_true", help="Exercise the source-only typed inventory in a clean folder.")
    parser.add_argument("--close", action="store_true", help="Close a private debug session at a live breakpoint.")
    args = parser.parse_args()
    if args.inventory_only and (args.close or args.live_only):
        parser.error("--inventory-only uses a separate project without HTTP.")
    for trust in ([True] if args.trusted_only or args.close else [False, True]):
        folder = Path(tempfile.mkdtemp(prefix="give-f.", dir="/tmp")).resolve()
        print("Private editor", folder, flush=True)
        try:
            verify(folder, args.vsix.resolve(), trust, args.live_only, args.close, args.inventory_only)
        except BaseException:
            print("Check diagnostics in", folder)
            raise
        else:
            shutil.rmtree(folder)
