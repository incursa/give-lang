"""Build an unmodified pinned upstream CLI and a separate library timing driver."""
import hashlib
import json
import os
import shutil
import subprocess
import tempfile
import urllib.request
from pathlib import Path

HERE = Path(__file__).resolve().parent
WORK = HERE.parents[1] / "tmp" / "fclones-reference"
REVISION = "a74f90d293e05856d19a4c0ac2b29b46ef16cf23"
ARCHIVE = "6281c4835d66cdd63381b53ce487a92969e111486d16e19d054a7d6512fe9d60"
URL = f"https://codeload.github.com/pkolaczk/fclones/tar.gz/{REVISION}"


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def build():
    WORK.mkdir(parents=True, exist_ok=True)
    archive = WORK / f"{REVISION}.tar.gz"
    if not archive.exists():
        with urllib.request.urlopen(URL, timeout=90) as response:
            data = response.read()
        if hashlib.sha256(data).hexdigest() != ARCHIVE:
            raise ValueError("Archive digest mismatch")
        with archive.open("xb") as dest:
            dest.write(data)
    if sha(archive) != ARCHIVE:
        raise ValueError("Cached archive digest mismatch")
    # A fresh source tree prevents reuse of edited sources. Cache build products
    # separately so repeated builds can reuse locked dependency compilations.
    folder = Path(tempfile.mkdtemp(dir=WORK, prefix="source-"))
    subprocess.run(["tar", "-xzf", archive, "-C", folder], check=True)
    src = folder / f"fclones-{REVISION}"
    target = WORK / "target"
    flags = ["cargo", "build", "--release", "--locked", "--jobs", "2",
             "--target-dir", str(target), "-p", "fclones"]
    subprocess.run([*flags, "--bin", "fclones"], cwd=src, check=True)
    # Only after the CLI is built, add a distinct binary target to this scratch copy.
    driver = src / "fclones/src/bin/discovery.rs"
    driver.parent.mkdir(exist_ok=True)
    shutil.copyfile(HERE / "discovery.rs", driver)
    subprocess.run([*flags, "--bin", "discovery"], cwd=src, check=True)
    provenance = {
        "revision": REVISION, "archive_sha256": ARCHIVE, "url": URL,
        "lock_sha256": sha(src / "Cargo.lock"), "driver_sha256": sha(driver),
        "build": "cargo build --locked --release --jobs 2 -p fclones --bin <name>",
        "rustflags": os.environ.get("RUSTFLAGS", ""),
        "rustc": subprocess.check_output(["rustc", "-vV"], text=True).strip(),
        "cargo": subprocess.check_output(["cargo", "-V"], text=True).strip(),
        "binaries": {name: sha(target / "release" / name)
                     for name in ("fclones", "discovery")},
    }
    (WORK / "build.json").write_text(json.dumps(provenance, indent=2) + "\n")
    print(WORK / "build.json")


if __name__ == "__main__":
    build()
