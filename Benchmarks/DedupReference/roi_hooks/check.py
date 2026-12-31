"""Compare hook-enabled and ordinary PARSEC builds on two generated controls."""
import json
from pathlib import Path
import re
import subprocess
import sys
import tempfile

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from prepare import WORK, require, sha
from run import PTHREADS, SERIAL, verify


def invoke(root, binary, *args):
    process = subprocess.run([WORK / "bin" / binary, *args], cwd=root, capture_output=True,
                             check=True, timeout=60)
    if binary.endswith("-roi"):
        match = re.fullmatch(rb'MONAD_ROI (\{"wall_ns":[0-9]+,"cpu_ns":[0-9]+\})\n',
                             process.stderr)
        require(match, f"Unexpected stderr from {binary}: {process.stderr!r}")
        clocks = json.loads(match[1])
        require(min(clocks.values()) > 0, f"Empty clock sample from {binary}")
        return clocks
    require(not process.stderr, f"Unexpected stderr from {binary}: {process.stderr!r}")


def check(root, variant, threads, case):
    data = (WORK / "inputs" / f"{case}.dat").read_bytes()
    (root / "input").write_bytes(data)
    args = ["-c", "-p", "-t", str(threads), "-i", "input", "-o"]
    invoke(root, variant, *args, "plain.ddp")
    clocks = invoke(root, variant + "-roi", *args, "hook.ddp")
    encoded = (root / "hook.ddp").read_bytes()
    require(encoded == (root / "plain.ddp").read_bytes(), "Instrumentation changed archive")
    stats = verify(data, encoded)
    expected = SERIAL if variant == "serial" else PTHREADS
    require(stats["decisions_sha256"] == expected[case], "Unexpected chunk decisions")
    invoke(root, "serial-roi", "-u", "-i", "hook.ddp", "-o", "decoded")
    require(data == (root / "decoded").read_bytes(), "Upstream round trip failed")
    return dict(case=case, variant=variant, threads=threads, encode_roi=clocks,
                same_archive=True, decoded=True, **stats)


def main():
    manifest = json.loads((WORK / "roi-build.json").read_text())
    baseline = json.loads((WORK / "build.json").read_text())
    for key in ("revision", "package_tree", "mbuffer_pthreads_sha256", "makefile_sha256"):
        require(manifest[key] == baseline[key], f"Different builds for {key}")
    for build in (manifest, baseline):
        for name, digest in build["binary_sha256"].items():
            require(sha((WORK / "bin" / name).read_bytes()) == digest, f"Stale binary {name}")
    results = []
    for variant, threads in (("serial", 1), ("pthreads", 1), ("pthreads", 2)):
        for case in ("zeros", "mixed"):
            with tempfile.TemporaryDirectory(dir=WORK) as path:
                results.append(check(Path(path), variant, threads, case))
    print(json.dumps(dict(build=manifest, baseline_sha256=baseline["binary_sha256"],
                          results=results), indent=2))


if __name__ == "__main__":
    main()
