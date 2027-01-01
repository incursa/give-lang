# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Shared SDK publishing environment for CIL and Native AOT."""
from hashlib import sha256
import json
import os
from pathlib import Path
import platform
import re
import subprocess
import sys


def manifest(folder, target, plan=None):
    try:
        api = json.loads((folder / "api.json").read_bytes())
    except (OSError, ValueError) as error:
        raise SystemExit(f"Target '{target}' requires a readable compiler api.json. {error}") from None
    if not isinstance(api, dict):
        raise SystemExit(f"Target '{target}' requires a compiler manifest object in api.json.")
    if not isinstance(api.get("planSha256"), str) or not re.fullmatch("[0-9a-f]{64}", api["planSha256"]):
        raise SystemExit(f"Target '{target}' requires the plan digest in api.json.")
    # Only compile-plan consumes the exact bytes of a caller-supplied plan.
    # Source and frozen readers construct a plan inside the compiler.
    if plan is not None:
        verify_image(Path(plan), api["planSha256"], target)
    return api


def require_file(path, target):
    if not path.is_file() or not path.stat().st_size:
        raise SystemExit(f"Target '{target}' requires a nonempty {path.name}. No image was published.")


def verify_image(path, digest, target):
    require_file(path, target)
    actual = sha256()
    with path.open("rb") as source:
        for block in iter(lambda: source.read(1024 * 1024), b""):
            actual.update(block)
    if actual.hexdigest() != digest:
        raise SystemExit(f"Target '{target}' received {path.name} with a different digest from api.json.")


def standalone(folder, name):
    executable = folder / (name + (".exe" if os.name == "nt" else ""))
    if not executable.is_file() or not executable.stat().st_size:
        raise SystemExit(f"Target 'aot' did not produce {executable.name}. No image was published.")
    if any((folder / file).exists() for file in (name + ".dll", name + ".runtimeconfig.json", "GiveNumeric.dll")):
        raise SystemExit(f"Target 'aot' produced a managed host for {name}. Expected a Native AOT executable.")
    return executable


def publish(command, native):
    def failed(code):
        target = "aot" if native else "jit"
        print(f"Target '{target}' failed during dotnet publish. No image was published.", file=sys.stderr)
        raise SystemExit(code)

    if not native or sys.platform != "darwin":
        result = subprocess.run(command)
        if result.returncode:
            failed(result.returncode)
        return

    # Append optional paths only to the publish child's environment.
    env = os.environ.copy()
    supplied = env.get("LIBRARY_PATH")
    paths = supplied.split(os.pathsep) if supplied else []
    roots = ["/opt/homebrew", "/usr/local"]
    if platform.machine() == "x86_64":
        roots.reverse()
    for root in roots:
        for package in ("openssl@3", "brotli"):
            directory = Path(root) / "opt" / package / "lib"
            if directory.is_dir() and directory.as_posix() not in paths:
                paths.append(directory.as_posix())
    if paths:
        env["LIBRARY_PATH"] = os.pathsep.join(paths)

    # MSBuild can forward linker errors on either stream.
    result = subprocess.run(command, env=env, capture_output=True)
    sys.stdout.buffer.write(result.stdout)
    sys.stderr.buffer.write(result.stderr)
    if result.returncode:
        name = rb"(?:ssl|crypto|brotli(?:common|dec|enc)?)"
        missing = rb"library ['\"]%s['\"] not found|library not found for -l%s\b" % (name, name)
        if any(re.search(missing, log) for log in (result.stdout, result.stderr)):
            print("For macOS Native AOT, set LIBRARY_PATH for this command to the colon-separated "
                  "OpenSSL and Brotli library directories for the target architecture.", file=sys.stderr)
        failed(result.returncode)
