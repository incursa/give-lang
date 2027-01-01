# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Recreate the benchmark readers and measured source inputs for offline checks."""
from argparse import ArgumentParser
from hashlib import sha256
from io import BytesIO
import os
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
SNAPSHOT = HERE / "capture-sources.zip"
DIGEST = "7a834a409bf111222db03a2347095d3cdad8a47d376df8487d4c7e915f05ec48"


def stage(destination):
    # Pin the readers before running them. Captures, receipts and expected
    # reports always come from the checkout under test.
    raw = SNAPSHOT.read_bytes()
    if sha256(raw).hexdigest() != DIGEST:
        raise ValueError("The archived benchmark sources have changed")
    destination.mkdir()
    with ZipFile(BytesIO(raw)) as archive:
        inputs = set(archive.namelist())

        def copy(source, target):
            # Only write paths selected from this checkout. No archive entry
            # can introduce a new path or replace a captured result.
            name = Path(source).relative_to(ROOT).as_posix()
            if name not in inputs:
                return shutil.copyfile(source, target)
            if Path(source).suffix not in {".cs", ".csproj", ".py", ".sh", ".c", ".h", ".in", ".txt", ".md"}:
                raise ValueError(f"Unexpected archived input {name}")
            inputs.remove(name)
            Path(target).write_bytes(archive.read(name))
            return target

        shutil.copytree(ROOT / "Benchmarks", destination / "Benchmarks", copy_function=copy,
                        ignore=shutil.ignore_patterns("bin", "obj", "tmp", "__pycache__", SNAPSHOT.name))
        trace = Path("Experiments/Runtime/CallbackTrace.cs")
        (destination / trace).parent.mkdir(parents=True)
        copy(ROOT / trace, destination / trace)
        if inputs:
            raise ValueError(f"Unmatched archived sources: {sorted(inputs)}")
    (destination / "tmp").mkdir()


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--prepare", type=Path, help="stage individual offline checks in a new directory")
    args = parser.parse_args()
    if args.prepare:
        target = args.prepare.resolve()
        if target.is_relative_to(ROOT / "Benchmarks"):
            parser.error("Choose a new directory outside Benchmarks")
        stage(target)
        return
    scratch = ROOT / "tmp"
    scratch.mkdir(exist_ok=True)
    env = os.environ.copy()
    env.setdefault("GIVE_LAB_HOLD", str(scratch / "HOLD"))
    with TemporaryDirectory(dir=scratch, prefix="capture-") as directory:
        target = Path(directory) / "replay"
        stage(target)
        subprocess.run(["sh", str(HERE / "verify.sh")], cwd=target, env=env, check=True)


if __name__ == "__main__":
    main()
