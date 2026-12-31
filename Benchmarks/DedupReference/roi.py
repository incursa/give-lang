"""Build native PARSEC Dedup with clocks at its own region-of-interest hooks."""
import io
import json
import os
from pathlib import Path
import shlex
import shutil
import subprocess
import sys
import tarfile
import tempfile

sys.dont_write_bytecode = True
from prepare import HERE, PIN, TREE, WORK, require, sha, source

HOOKS = HERE / "roi_hooks"


def build(root):
    # The same pinned package and compiler flags as the regular reference.
    with tarfile.open(fileobj=io.BytesIO(source())) as package:
        for item in package:
            if item.isfile() and item.name.startswith("src/"):
                path = (root / item.name).resolve()
                require(path.is_relative_to(root), "Unexpected source path")
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(package.extractfile(item).read())

    cc = os.environ.get("CC", "cc")
    flags = ["-std=gnu11", "-O3", "-I.", "-DENABLE_PARSEC_HOOKS"]
    prefix = os.environ.get("OPENSSL_PREFIX")
    if not prefix and sys.platform == "darwin":
        for base in ("/opt/homebrew", "/usr/local"):
            candidate = Path(base) / "opt/openssl@3"
            if (candidate / "include/openssl/e_os2.h").exists():
                prefix = str(candidate)
                break
    if prefix:
        flags.append("-I" + prefix + "/include")
    env = dict(os.environ, CC=cc, CFLAGS=shlex.join(flags), LDFLAGS="roi_clock.o", LIBS="")
    mutex = sys.platform == "darwin"
    for variant in ("serial", "pthreads"):
        src = root / variant
        shutil.copytree(root / "src", src)
        if mutex and variant == "pthreads":
            mbuffer = src / "mbuffer.c"
            text = mbuffer.read_text()
            define = "#define ENABLE_SPIN_LOCKS\n"
            require(text.count(define) == 1, "Unexpected spinlock configuration")
            mbuffer.write_text(text.replace(define, ""))
        shutil.copyfile(HOOKS / "hooks.h", src / "hooks.h")
        subprocess.run([cc, *flags, "-Wall", "-D_XOPEN_SOURCE=600", "-c",
                        HOOKS / "clock.c", "-o", "roi_clock.o"], cwd=src, check=True)
        subprocess.run(["make", "-j2", "version=" + variant], cwd=src, env=env,
                       stdout=sys.stderr, check=True)

    out = WORK / "bin"
    out.mkdir(exist_ok=True)
    hashes = {}
    for variant in ("serial", "pthreads"):
        target = out / (variant + "-roi")
        (root / variant / "dedup").replace(target)
        hashes[target.name] = sha(target.read_bytes())
    return {"revision": PIN, "package_tree": TREE, "darwin_mutex": mutex,
            "mbuffer_pthreads_sha256": sha((root / "pthreads/mbuffer.c").read_bytes()),
            "makefile_sha256": sha((root / "src/Makefile").read_bytes()),
            "build_script_sha256": sha(Path(__file__).read_bytes()),
            "clocks": {"wall_ns": "CLOCK_MONOTONIC", "cpu_ns": "CLOCK_PROCESS_CPUTIME_ID"},
            "compiler": subprocess.check_output([cc, "--version"], text=True).splitlines()[0],
            "binary_sha256": hashes,
            "adapter_sha256": {p: sha((HOOKS / p).read_bytes()) for p in ("clock.c", "hooks.h")}}


if __name__ == "__main__":
    WORK.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=WORK) as tmp:
        manifest = build(Path(tmp).resolve())
    output = json.dumps(manifest, indent=2)
    (WORK / "roi-build.json").write_text(output + "\n")
    print(output)
