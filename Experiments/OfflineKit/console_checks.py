# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Black-box checks for both compiled Console code and the optional checked player."""
import json
import shutil
import subprocess
from tempfile import TemporaryFile

from pty_check import prompts, terminal


def require(ok, detail):
    if not ok:
        raise AssertionError(detail)


def exercise(argv, cases, cwd, env):
    check_cases(argv, cases, cwd, env)
    prompts(argv, env, cwd)
    # One request must leave the next program's LF-delimited input intact,
    # including after the request fails. Check the shared descriptor itself.
    for text, expected in ((b"13", 0), (b"four", 1), (b"-1", 1), (b"322122541", 1)):
        rest = "Next ☕\n".encode()
        with TemporaryFile(dir=cwd, buffering=0) as stream:
            stream.write(text + b"\n" + rest)
            stream.seek(0)
            response = subprocess.run(argv, cwd=cwd, env=env, stdin=stream, capture_output=True, timeout=12)
            require(response.returncode == expected and stream.read() == rest,
                    (argv, text, "consumed the next request", response))


def check_cases(argv, cases, cwd, env):
    for number, case in enumerate(cases, 1):
        p = subprocess.run(argv, cwd=cwd, env=env, input=case["input"].encode(), capture_output=True, timeout=15)
        failure = case.get("failure")
        require(p.returncode == (1 if failure else case["exit"]) and
                p.stdout == case["stdout"].encode() and
                p.stderr == ((failure + "\n").encode() if failure else b""),
                (argv, number, p.returncode, p.stdout, p.stderr))


def check_direct(path):
    headers = subprocess.check_output(["otool", "-l", path], text=True)
    require("sectname __give_plan" not in headers and "LC_RPATH" not in headers, path)
    require(subprocess.check_output(["lipo", "-archs", path]).strip() == b"arm64", path)
    deps = subprocess.check_output(["otool", "-L", path], text=True).splitlines()[1:]
    require(deps and all(line.strip().startswith(("/usr/lib/", "/System/Library/")) for line in deps), deps)
    data = path.read_bytes()
    for marker in (b"give.entries.", b"monad.computation.", b"EntryRunner", b"libcoreclr",
                   b"Monad.MapExecution", b"Monad.Compiler", b"program.json"):
        require(marker not in data, (path, marker))


def check_image(path, plan):
    # Check the bytes in the section, rather than testing a plan next to the app.
    commands = subprocess.check_output(["otool", "-l", path], text=True)
    sections = commands.split("sectname __give_plan")
    require(len(sections) == 2, path)
    section = sections[1].split("Section")[0].split("Load command")[0].split()
    require(section[:2] == ["segname", "__TEXT"], path)
    offset = int(section[section.index("offset") + 1])
    size = int(section[section.index("size") + 1], 16)
    with path.open("rb") as app:
        app.seek(offset)
        require(app.read(size) == plan.read_bytes(), path)
    require(subprocess.check_output(["lipo", "-archs", path]).strip() == b"arm64", path)
    deps = subprocess.check_output(["otool", "-L", path], text=True).splitlines()[1:]
    require(deps and all(lib.strip().startswith(("/usr/lib/", "/System/Library/")) for lib in deps), deps)


def rejected_images(tools, work, env, package):
    # Relink deliberately invalid data. No user operation can run before
    # the mapped plan passes the same wire and authority checks.
    work.mkdir()
    (work / "profile").symlink_to(tools, target_is_directory=True)
    raw = package.read_bytes()
    damaged = json.loads(raw)
    ordered = [step for body in damaged["bodies"] for step in body["exports"][0]["plan"]["steps"]
               if step["previous"] is not None]
    ordered[0]["previous"] = None
    for data, reason in [
        (json.dumps(damaged).encode(), b"ordered predecessors"),
        (b'{"library":{},' + raw[1:], b"no scalar library"),
        (b'{"exports":[],' + raw[1:], b"Malformed entry package"),
    ]:
        (work / "program.json").write_bytes(data)
        sdk = ["/usr/bin/xcrun", "--sdk", "macosx"]
        root = subprocess.check_output([*sdk, "--show-sdk-path"], text=True).strip()
        version = subprocess.check_output([*sdk, "--show-sdk-version"], text=True).strip()
        subprocess.run([*sdk, "ld", "-arch", "arm64", "-platform_version", "macos", "12.0", version,
                        "-syslibroot", root, "-L" + root + "/usr/lib/swift", "@profile/console.rsp", "-lSystem"],
                       cwd=work, check=True, timeout=30)
        p = subprocess.run([work / "app"], cwd=work, env=env, input=b"13\n", capture_output=True, timeout=10)
        require(p.returncode == 1 and not p.stdout and reason in p.stderr, (reason, p))
        (work / "app").unlink()


def prepare(call, kit, project, inbox, env, native):
    sample = project / "Kiosk"
    shutil.copytree(kit / "Kiosk", sample)
    source = "Kiosk/Kiosk.gv"
    cases = json.loads((sample / "Kiosk.gv.tests.json").read_bytes())["cases"]
    require(len(cases) == 7, cases)
    give = kit / "give"
    terminal([give, "test", source], env, project, None, b"PASS Kiosk/Kiosk.gv.tests.json (7 cases)\r\n", 0, b"")
    exercise([give, "run", source], cases, project, env)
    call("build", source, "Print shop")
    folder = inbox / "Print shop"
    shutil.copytree(project / "Print shop", folder, symlinks=True)
    if not native:
        call("native", source, "Shop", code=1, error="Give Native")
        return cases

    rejected_images(kit / "native-tools", project / "invalid embedded images", env, folder / "libexec/program.json")
    for file, name, app in [("Hello.gv", "Hello", project / "Hello App"),
                            (source, "Print ☕", folder)]:
        note = call("native", "--player", file, name + " player")
        require("embedded checked Console plan" in note, note)
        check_image(project / (name + " player"), app / "libexec/program.json")
        note = call("native", file, name)
        require("compiled Console CIL with Native AOT" in note, note)
        check_direct(project / name)
        shutil.copy2(project / name, inbox / name)
    call("native", source, "Print ☕", code=1, error="new file")
    shop = project / source
    original = shop.read_text()
    shop.write_text(original.replace("= 80;", "= 90;"))
    call("test", source, code=1, error="Expected stdout")
    call("native", source, "Revised shop")
    check_direct(project / "Revised shop")
    shutil.copy2(project / "Revised shop", inbox / "Revised shop")
    shop.write_text(original.replace("= 80;", "= ;"))
    call("native", source, "Invalid", code=1, error="Kiosk.gv(")
    require(not (project / "Invalid").exists() and not list(project.glob(".give-native.*")), "failed publication")
    return cases


def relocated(call, cases, inbox, env, native):
    exercise([inbox / "Print shop/run"], cases, inbox, env)
    if native:
        # Decoy files beside the executable have no authority.
        (inbox / "program.json").write_bytes(b"wrong")
        exercise([inbox / "Print ☕"], cases, inbox, env)
        require(call(exe=inbox / "Hello", cwd=inbox) == "Hello, Give!\n", "Hello")
        require(call(exe=inbox / "Revised shop", cwd=inbox, data=b"13\n") ==
                "How many labels?\nPrice 180 cents\n", "stale price")
        call("13", exe=inbox / "Print ☕", cwd=inbox, code=1, error="no arguments")
        require(call(exe=inbox / "Ask native", cwd=inbox, data="João\r\n".encode()) ==
                "Your name?\nHello, João!\n", "native UTF-8")
    print("PASS Kiosk, 7 results on each route and exact terminal prompts, native=" + str(native))
