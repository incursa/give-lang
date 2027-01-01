"""Build only the pinned Dedup kernel, with all external artifacts below tmp/."""
import hashlib
import io
import json
import os
from pathlib import Path
import platform
import shlex
import shutil
import subprocess
import sys
import tarfile
import tempfile

HERE = Path(__file__).resolve().parent
WORK = HERE.parents[1] / "tmp" / "dedup-reference"
URL = "https://github.com/cirosantilli/parsec-benchmark.git"
PIN = "9484e00b731815533b0014c5db8615865cafa8c0"
PKG = "pkgs/kernels/dedup"
TREE = "c5f80800b314743b79b39c3e65f5b4e59a95959c"
CORE = ("https://raw.githubusercontent.com/bamos/parsec-benchmark/"
        "5adc83efd9e35ce1191934a7b84599b18d26aa31/" + PKG + "/inputs/")
OFFICIAL = {
    "test": ("test.dat", "ada9fb08b78e630669e433d975d3fcd9ef88f6e9b31f8969c3a6566e94f72f0a",
             "dc122cd797e76d1e0b07efe6262829098581816f1727d9a883bd4052a4e659ef"),
    "simdev": ("hamlet.dat", "ee2a1b090f3c1073511e5d17210969c5359ce301874507182b77dcaca243fda3",
               "0a4de51504d2e72aee2c969b421f4af9b8fa40f5d9e67ca1815c4d9271cff30a"),
}


def sha(data):
    return hashlib.sha256(data).hexdigest()


def require(condition, message):
    if not condition:
        raise ValueError(message)


def inputs(generated_only):
    root = WORK / "inputs"
    root.mkdir(parents=True, exist_ok=True)
    stream = hashlib.shake_256(b"dedup-r19").digest(8 << 20)
    controls = {"unique": stream, "mixed": stream[:1 << 20] * 8,
                "aligned": stream[:1052048] * 8, "zeros": bytes(65536)}
    result = {}
    for name, data in controls.items():
        (root / f"{name}.dat").write_bytes(data)
        result[name] = {"kind": "generated", "sha256": sha(data)}
    if not generated_only:
        for name, (member, archive_hash, file_hash) in OFFICIAL.items():
            url = CORE + f"input_{name}.tar"
            path = root / f"{name}.tar"
            if not path.exists() or sha(path.read_bytes()) != archive_hash:
                data = subprocess.check_output(["curl", "-fsSL", "--retry", "2",
                                                "--max-time", "120", url])
                require(sha(data) == archive_hash, f"Archive mismatch for {name}")
                path.write_bytes(data)
            with tarfile.open(path) as archive:
                data = archive.extractfile(member).read()
            require(sha(data) == file_hash, f"Input mismatch for {name}")
            (root / f"{name}.dat").write_bytes(data)
            result[name] = {"kind": "PARSEC 3.0 core", "sha256": file_hash, "url": url,
                            "archive_sha256": archive_hash, "member": member}
    return result


def source():
    repo = WORK / "git"
    git = ["git", "-C", repo]
    if not (repo / ".git").exists():
        subprocess.run(["git", "init", "-q", repo], check=True)
        subprocess.run(git + ["remote", "add", "origin", URL], check=True)
    if subprocess.call(git + ["cat-file", "-e", PIN], stderr=subprocess.DEVNULL):
        subprocess.run(git + ["fetch", "-q", "--depth=1", "--no-tags",
                              "--filter=blob:none", "origin", PIN], check=True)
    tree = subprocess.check_output(git + ["rev-parse", PIN + ":" + PKG]).decode().strip()
    require(tree == TREE, "Unexpected Dedup package tree")
    # Batch the selected blobs to avoid a separate network round trip per file.
    files = subprocess.check_output(git + ["ls-tree", "-r", PIN, "LICENSE", "version", PKG])
    ids = b"".join(line.split()[2] + b"\n" for line in files.splitlines())
    states = subprocess.check_output(git + ["cat-file", "--batch-check"], input=ids,
                                     env=dict(os.environ, GIT_NO_LAZY_FETCH="1"))
    if b"missing" in states:
        subprocess.run(git + ["fetch", "-q", "--no-tags", "--no-write-fetch-head",
                              "--stdin", "origin"], input=ids, check=True)
    (WORK / "LICENSE").write_bytes(subprocess.check_output(git + ["show", PIN + ":LICENSE"]))
    return subprocess.check_output(git + ["archive", TREE])


def build(tmp):
    with tarfile.open(fileobj=io.BytesIO(source())) as package:
        for item in package:
            if item.isfile():
                target = (tmp / item.name).resolve()
                require(target.is_relative_to(tmp.resolve()), "Unexpected package path")
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_bytes(package.extractfile(item).read())
    out = WORK / "bin"
    out.mkdir(exist_ok=True)
    compiler = os.environ.get("CC", "cc")
    flags = ["-std=gnu11", "-O3", "-I."]
    prefix = os.environ.get("OPENSSL_PREFIX")
    if not prefix and sys.platform == "darwin":
        for base in ("/opt/homebrew", "/usr/local"):
            path = Path(base) / "opt/openssl@3"
            if (path / "include/openssl/e_os2.h").exists():
                prefix = str(path)
                break
    if prefix:
        flags.append("-I" + prefix + "/include")
    fixes = []
    for variant in ("serial", "pthreads"):
        src = tmp / variant
        shutil.copytree(tmp / "src", src)
        if variant == "pthreads" and sys.platform == "darwin":
            path = src / "mbuffer.c"
            text = path.read_text()
            define = "#define ENABLE_SPIN_LOCKS\n"
            require(text.count(define) == 1, "Unexpected spinlock configuration")
            path.write_text(text.replace(define, ""))
            fixes.append("pthreads mbuffer.c drop ENABLE_SPIN_LOCKS for Darwin mutex fallback")
        env = dict(os.environ, CC=compiler, CFLAGS=shlex.join(flags), LDFLAGS="", LIBS="")
        subprocess.run(["make", "-j2", "version=" + variant], cwd=src, env=env,
                       stdout=sys.stderr, check=True)
        shutil.copy2(src / "dedup", out / variant)
        if variant == "serial":
            subprocess.run([compiler, *flags, "-Wall", "-fno-strict-aliasing",
                            "-D_XOPEN_SOURCE=600", HERE / "kernel.c", "rabin.o",
                            "sha.o", "hashtable.o", "-lm", "-o", out / "kernel"],
                           cwd=src, check=True)
    # Report the system zlib actually linked by -lz. Python may use another build.
    probe = tmp / "zversion"
    subprocess.run([compiler, "-x", "c", "-", "-o", probe, "-lz"], check=True,
                   input=b"#include <stdio.h>\n#include <zlib.h>\nint main(void){puts(zlibVersion());}\n")
    return {"url": URL, "revision": PIN, "package_tree": TREE,
            "zlib_runtime": subprocess.check_output([probe], text=True).strip(),
            "makefile_sha256": sha((tmp / "src/Makefile").read_bytes()),
            "mbuffer_pthreads_sha256": sha((tmp / "pthreads/mbuffer.c").read_bytes()),
            "prepare_sha256": sha((HERE / "prepare.py").read_bytes()),
            "version": (tmp / "version").read_text().strip(), "fixes": fixes,
            "compiler": subprocess.check_output([compiler, "--version"], text=True).splitlines()[0],
            "cflags_before_makefile": [f.replace(prefix, "$OPENSSL_PREFIX") if prefix else f
                                      for f in flags],
            "os": platform.system(), "arch": platform.machine(),
            "binary_sha256": {v: sha((out / v).read_bytes()) for v in ("serial", "pthreads", "kernel")},
            "kernel_source_sha256": sha((HERE / "kernel.c").read_bytes())}


def prepare(generated_only):
    require(sys.byteorder == "little", "Decision stream requires little-endian host")
    cases = inputs(generated_only)
    with tempfile.TemporaryDirectory(dir=WORK) as path:
        manifest = build(Path(path))
    manifest["inputs"] = cases
    (WORK / "build.json").write_text(json.dumps(manifest, indent=2) + "\n")
    return manifest
