"""Verify or materialize exact source configurations for the CLR service studies."""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import subprocess
import tempfile
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
BASE = "b100aebbecf4087dd3efb3c330590678d808e6d5"
TREE = "c2fd5996cc3e7299f7673f49da9a2d3fad5e4605"


def require(ok, message):
    if not ok:
        raise ValueError(message)


def read():
    manifest = json.loads((HERE / "inputs.json").read_bytes())
    require((manifest["base"], manifest["tree"]) == (BASE, TREE), "unexpected base revision")
    variants = manifest["variants"]
    paths = manifest["sha256"]
    require(set(paths) == {name for order in variants.values() for name in order}, "unreferenced input")
    with ZipFile(HERE / "inputs.zip") as files:
        require(sorted(files.namelist()) == sorted(name + ".patch" for name in paths), "unexpected patch set")
        patches = {name: files.read(name + ".patch") for name in paths}
    for name, patch in patches.items():
        require(sha256(patch).hexdigest() == paths[name], f"{name} digest mismatch")
        targets = [line[4:].split()[0] for line in patch.splitlines() if line.startswith(b"+++ ")]
        require(targets and all(t.startswith(b"b/Experiments/") and b".." not in t.split(b"/")
                                for t in targets), f"{name} invalid destinations")
    for name, order in variants.items():
        require(len(order) == len(set(order)), f"{name} duplicate overlay")
    return variants, patches


def materialize(directory, order, patches):
    destination = directory.absolute()
    require(not destination.exists() and not destination.is_symlink(), "choose a new output directory")
    git = ["git", "--no-replace-objects", "-C", str(HERE)]
    actual = subprocess.check_output([*git, "rev-parse", BASE + "^{tree}"], text=True).strip()
    require(actual == TREE, "unexpected reference tree")
    destination.mkdir()
    with tempfile.TemporaryFile() as archive:
        subprocess.run([*git, "archive", "--format=tar", BASE], check=True, stdout=archive)
        archive.seek(0)
        subprocess.run(["tar", "-xf", "-"], cwd=destination, check=True, stdin=archive)
    # A destination can itself be under a checkout. Always patch its own
    # extracted files, independent of the caller's working tree and index.
    env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
    env["GIT_CEILING_DIRECTORIES"] = str(destination.resolve().parent)
    for name in order:
        subprocess.run(["git", "apply", "--no-index", "--whitespace=error", "-"],
                       input=patches[name], cwd=destination, env=env, check=True)
    print(f"Prepared {destination} from {BASE} with {len(order)} overlays")


def main():
    variants, patches = read()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("variant", choices=sorted(variants), nargs="?")
    parser.add_argument("destination", type=Path, nargs="?")
    args = parser.parse_args()
    if args.variant is None:
        print(f"PASS {len(patches)} pinned inputs, {len(variants)} service builds")
    elif args.destination is None:
        parser.error("provide a new destination")
    else:
        materialize(args.destination, variants[args.variant], patches)


if __name__ == "__main__":
    main()
