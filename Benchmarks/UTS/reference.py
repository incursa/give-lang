"""Track B. Build upstream UTS and time fresh processes with checked results."""
import hashlib
import json
import platform
import re
import resource
import subprocess
import sys
import tempfile
import time
import urllib.request
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
TMP = ROOT / "tmp"
URL = "https://zenodo.org/records/7328332/files/uts-benchmark-code.zip"
SHA256 = "f8a6619ec6446b59aadf2f83510102961af64be63d3898c6f0ef5ba115a0d6a6"
REVISION = "722e896caa09fcab621312b1aca528c1985cf3c6"
CASES = {
    "T1": ("-t 1 -a 3 -d 10 -b 4 -r 19", (4130071, 3305118, 10)),
    "T3": ("-t 0 -b 2000 -q 0.124875 -m 8 -r 42", (4112897, 3599034, 1572))
}
BUILD = "cc -O3 -DBRG_RNG uts.c uts_dfs.c rng/brg_sha1.c -lm -o uts-dfs".split()
HOST = "tmp/uts-build/bin/UTS/release/UTS.dll"


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def build():
    TMP.mkdir(exist_ok=True)
    archive = TMP / "uts-benchmark-code.zip"
    if not archive.exists():
        with urllib.request.urlopen(URL, timeout=60) as response:
            data = response.read()
        if hashlib.sha256(data).hexdigest() != SHA256:
            raise ValueError("Downloaded UTS archive checksum mismatch")
        archive.write_bytes(data)
    if sha(archive) != SHA256:
        raise ValueError("Cached UTS archive checksum mismatch")
    target = Path(tempfile.mkdtemp(prefix="uts-native-", dir=TMP))
    with zipfile.ZipFile(archive) as package:
        package.extractall(target)
    source = target / ("uts-benchmark-code-" + REVISION)
    workloads = (source / "sample_trees.sh").read_text()
    for tree, (args, _) in CASES.items():
        if f'export {tree}="{args}"' not in workloads:
            raise ValueError(f"Upstream arguments differ for {tree}")
    subprocess.run(BUILD, cwd=source, check=True)
    subprocess.run(["dotnet", "build", "Benchmarks/UTS", "-c", "Release", "-m:1",
                    "--artifacts-path", "tmp/uts-build"], cwd=ROOT, check=True, stdout=sys.stderr)
    return source / "uts-dfs"


def run(binary, tree, variant):
    flags, expected = CASES[tree]
    if variant == "native":
        cmd = [str(binary), *flags.split()]
    else:
        engine, workers = variant.split("-")
        cmd = ["dotnet", HOST, "--once", tree, engine, workers, "0" if workers == "1" else "256"]
    before = resource.getrusage(resource.RUSAGE_CHILDREN)
    start = time.perf_counter_ns()
    text = subprocess.check_output(cmd, cwd=ROOT, timeout=90, text=True)
    elapsed = time.perf_counter_ns() - start
    after = resource.getrusage(resource.RUSAGE_CHILDREN)
    cpu = (after.ru_utime - before.ru_utime) + (after.ru_stime - before.ru_stime)
    if variant == "native":
        match = re.search(r"Tree size = (\d+), tree depth = (\d+), num leaves = (\d+)", text)
        if not match or "UTS - Unbalanced Tree Search 2.1" not in text:
            raise ValueError(text)
        nodes, depth, leaves = map(int, match.groups())
        output = text
    else:
        output = json.loads(text)
        result = output["result"]
        nodes, leaves, depth = (result[key] for key in ("nodes", "leaves", "depth"))
    if (nodes, leaves, depth) != expected:
        raise ValueError(f"{tree} {variant} disagrees with upstream statistics")
    return dict(tree=tree, variant=variant, wallNs=elapsed, cpuSeconds=cpu,
                nodesPerSecond=nodes * 1e9 / elapsed, output=output)


def main():
    binary = build()
    cases = [(tree, variant) for tree in CASES for variant in
             ("native", "CSharp-1", "MonadCil-1", "CSharp-2", "MonadCil-2")]
    samples = []
    for r in range(4):
        for tree, variant in cases:
            result = run(binary, tree, variant)
            if r:
                samples.append(result)
        cases.reverse()
    print(json.dumps(dict(benchmark="UTS 2.1", track="B", warmups=1, repeats=3,
                          command="python3 Benchmarks/UTS/reference.py", sourceBase="9b6188d",
                          url=URL, revision=REVISION, sha256=SHA256, cases=CASES,
                          nativeBuild=BUILD, nativeSha256=sha(binary), hostSha256=sha(ROOT / HOST),
                          system=platform.platform(), python=platform.python_version(),
                          compiler=subprocess.check_output(["cc", "--version"], text=True).splitlines()[0],
                          dotnetSdk=subprocess.check_output(["dotnet", "--version"], cwd=ROOT, text=True).strip(),
                          samples=samples)))


if __name__ == "__main__":
    main()
