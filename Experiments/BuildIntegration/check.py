# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise real SDK builds, with the optional prebuilt tool in a path with spaces."""

import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
TOOLS = HERE.parent / "Library" / "bin" / "Release" / "net10.0"
TMP = HERE.parents[1] / "tmp"


def execute(directory, *args, failure=None):
    proc = subprocess.run(["dotnet", *args], cwd=directory, stdout=subprocess.PIPE,
                          stderr=subprocess.STDOUT, text=True, timeout=120)
    if failure is not None:
        if not proc.returncode or failure not in proc.stdout or "supplier calls" in proc.stdout:
            raise AssertionError(f"Expected build failure containing {failure!r}\n{proc.stdout}")
    elif proc.returncode:
        raise AssertionError(f"dotnet {args}\n{proc.stdout}")
    return proc.stdout


def verify(directory):
    tools = directory / "CLI tools"
    shutil.copytree(TOOLS, tools)
    shutil.copytree(HERE / "Freight Rules", directory / "Freight Rules")
    shutil.copytree(HERE / "Consumer", directory / "Consumer", ignore=shutil.ignore_patterns("bin", "obj"))
    shutil.copy(HERE / "MonadSharp.targets", directory)
    compiler = tools / "Monad.Library.dll"
    consumer = directory / "Consumer"
    settings = ["-c", "Release", f"-p:MonadSharpCompiler={compiler}"]
    cache = consumer / "obj/Release/net10.0/MonadSharp/Dispatch.csproj"
    artifacts = cache / "compiled"
    stamp = cache / "fingerprint"
    output = consumer / "bin/Release/net10.0"
    manifest = directory / "Freight Rules/Freight.msproj.json"
    source = manifest.parent / "Charge.msf"
    imported = manifest.parent / "Shared Rates/Handling fee.msf"
    child = imported.parent / "Handling.msproj.json"

    def build(amount=555, assembly="Freight.Rules", docs=True, rebuild=True):
        before = stamp.stat().st_mtime_ns if stamp.exists() else None
        log = execute(consumer, "build", *settings, "-m:1", "-v:minimal")
        assert (f"Built {assembly}.dll" in log) == rebuild, log
        if not rebuild:
            assert stamp.stat().st_mtime_ns == before
        api = json.loads((artifacts / "api.json").read_text())
        assert api["assembly"] == assembly
        for name, field in [(assembly, "assemblySha256"), ("Monad.Runtime", "runtimeSha256")]:
            image = (output / f"{name}.dll").read_bytes()
            assert hashlib.sha256(image).hexdigest().upper() == api[field]
        assert (output / f"{assembly}.xml").exists() == docs
        if docs:
            assert b"delivery charge" in (output / f"{assembly}.xml").read_bytes()
        assert {p.stem for p in output.glob("*.dll")} == {"Dispatch", assembly, "Monad.Runtime"}
        assert not (output / "api.json").exists()
        result = execute(directory, output / "Dispatch.dll")
        assert result.strip() == f"Pickup 0 cents, delivery {amount} cents, supplier calls 1", result

    build()
    build(rebuild=False)
    # A same-size edit with the original timestamp defeats timestamp-only checks.
    old = imported.stat()
    imported.write_text(imported.read_text().replace("* 35", "* 40"))
    os.utime(imported, ns=(old.st_atime_ns, old.st_mtime_ns))
    build(570)
    # A whitespace-only edit still changes the imported manifest's content.
    child.write_text(child.read_text() + "\n")
    build(570)
    source.write_text(source.read_text().split("\n", 1)[1])
    build(570, docs=False)
    manifest.write_text(manifest.read_text().replace("Freight.Rules", "Freight.Revised"))
    build(570, "Freight.Revised", docs=False)
    assert "Freight.Rules" not in (output / "Dispatch.deps.json").read_text()
    print("PASS no-op, timestamp-preserving import edits, XML removal and assembly rename")

    shutil.copy(HERE / "Freight Rules/Charge.msf", source)
    shutil.copy(HERE / "Freight Rules/Freight.msproj.json", manifest)
    build(570)
    for target in ["Freight.Rules.xml", "Monad.Runtime.dll", "api.json"]:
        (artifacts / target).unlink()
        build(570)
    (artifacts / "Freight.Rules.dll").write_bytes(b"damaged")
    build(570)

    # Running through the SDK must stop on diagnostics, even with a good bin/ copy.
    original = imported.read_text()
    imported.write_text("int Handling(int parcels) { return Missing; }")
    execute(consumer, "run", *settings, failure="Handling fee.msf(1,36) MS5105")
    assert not stamp.exists() and not artifacts.exists()
    imported.write_text(original)
    build(570)
    imported.unlink()
    execute(consumer, "build", *settings, failure="Handling fee.msf")
    assert not stamp.exists()
    imported.write_text(original)
    build(570)
    manifest.write_text("{")
    execute(consumer, "build", *settings, failure="MS5299")
    assert not stamp.exists()
    shutil.copy(HERE / "Freight Rules/Freight.msproj.json", manifest)
    build(570)
    print("PASS missing and damaged artifacts, diagnostics, deletion and recovery")

    execute(consumer, "clean", *settings)
    assert not cache.exists()
    assert not list(output.glob("*.dll")) and not list(output.glob("*.xml"))
    build(570)
    compiler.unlink()
    execute(consumer, "build", *settings, failure="Could not locate Monad.Library.dll")
    print("PASS copied runtime and documentation, clean, rebuild and missing compiler")


if __name__ == "__main__":
    TMP.mkdir(exist_ok=True)
    # Exercise the build-only project reference first, then the detached DLL path.
    execute(HERE, "build", "Consumer", "-c", "Release", "-m:1")
    with tempfile.TemporaryDirectory(prefix="Build integration ", dir=TMP) as folder:
        verify(Path(folder))
