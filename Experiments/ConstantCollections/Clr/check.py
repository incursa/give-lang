# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build three Give projects in fresh directories and call the generated CLR API."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
FASTID = ROOT / "examples/fastid"
GIVE = ROOT / "give"


def source(name):
    if name != "Alphabet":
        return (HERE / f"{name}.gv").read_text(encoding="utf-8")
    decoder = (FASTID / "scalars/built/Alphabet.gv").read_text(encoding="utf-8")
    codec = (FASTID / "library/Codec.gv").read_text(encoding="utf-8")
    declaration, = re.findall(r'^private const string Alphabet = "[0-9A-Z]+";', codec, re.M)
    return decoder + "\n" + declaration + "\npublic int main(char c) { return Digit(c); }\n"


def failed_builds(project, kernel, env):
    # Force the previously unselected builder fault. Even a matching old
    # DLL/manifest pair must never be consumed after a failed invocation.
    good = project.read_text(encoding="utf-8")
    bad = good.replace("ByteCount(t) == 0", "ByteCount(t) != 0")
    fresh = project.parent / "failed"
    before = {p: p.read_bytes() for p in kernel.iterdir()}
    for code, output, diagnostic in [(bad, fresh, "GV2015"), (bad, kernel, "GV2015"),
                                     (good, kernel, "MS5299")]:
        project.write_text(code, encoding="utf-8")
        result = subprocess.run([GIVE, "compile", "--target", "cil,wasm", project, output], cwd=ROOT, env=env,
                                capture_output=True, text=True, timeout=180)
        if (result.returncode != 1 or result.stdout or diagnostic not in result.stderr
                or (code == bad and "DivisionByZero" not in result.stderr)):
            raise AssertionError((diagnostic, result.returncode, result.stdout, result.stderr))
        if fresh.exists() or before != {p: p.read_bytes() for p in kernel.iterdir()}:
            raise AssertionError("Failed build published or replaced output")
    print("PASS failed builder and occupied destination", flush=True)


def run_case(work, name, native, env):
    case = work / name
    case.mkdir()
    project = case / f"{name}.gv"
    project.write_text(source(name), encoding="utf-8")
    project.with_suffix(".gv.json").write_text(json.dumps(
        {"schema": "give.project.v3", "source": project.name}), encoding="utf-8")
    kernel = case / "kernel"
    subprocess.run([GIVE, "compile", "--target", "cil,wasm", project, kernel], cwd=ROOT, env=env, check=True, timeout=180)
    api = json.loads((kernel / "api.json").read_bytes())
    schema, leaf = ("v2", "char") if name == "Alphabet" else ("v1", "int")
    pin = hashlib.sha256((kernel / "GiveNumeric.dll").read_bytes()).hexdigest()
    expected = dict(schema="give.numeric." + schema, assembly="GiveNumeric",
                    type="Give.Generated.Numeric", method="Run", input=leaf, leaves=[leaf],
                    output="int", assemblySha256=pin)
    if any(api.get(k) != v for k, v in expected.items()):
        raise AssertionError((name, expected, api))

    for mode in (["jit", "aot"] if native else ["jit"]):
        runner = case / mode
        runner.mkdir()
        shutil.copyfile(HERE / "Check.csproj.in", runner / "Check.csproj")
        shutil.copyfile(HERE / "Check.cs", runner / "Check.cs")
        flags = ["-c", "Release", "-m:2", "-nr:false", "-v:q", "-o", "app"]
        if mode == "aot":
            flags += ["--use-current-runtime", "-p:PublishAot=true", "-p:IlcSingleThreaded=true"]
            if version := env.get("GIVE_RUNTIME_VERSION"):
                flags.append("-p:RuntimeFrameworkVersion=" + version)
        print(f"{name} {mode}", flush=True)
        subprocess.run(["dotnet", "publish" if mode == "aot" else "build", *flags],
                       cwd=runner, env=env, check=True, timeout=300)
        host = ["./app/Check"] if mode == "aot" else ["dotnet", "app/Check.dll"]
        subprocess.run([*host, name, pin], cwd=runner, env=env, check=True, timeout=30)
    if name == "Guard":
        failed_builds(project, kernel, env)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--aot", action="store_true", help="also require cached Native AOT packs and linker")
    args = parser.parse_args()
    with TemporaryDirectory() as tmp:
        work = Path(tmp).resolve()
        offline = work / "offline"
        offline.mkdir()
        env = dict(os.environ, RestoreSources=str(offline), NuGetAudit="false",
                   DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true", DOTNET_CLI_TELEMETRY_OPTOUT="1")
        for name in ("Alphabet", "Repeat", "Guard"):
            run_case(work, name, args.aot, env)


if __name__ == "__main__":
    main()
