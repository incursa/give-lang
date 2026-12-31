"""Compare the recorded live continuations with the exact candidate JIT process deltas."""
import gzip
from hashlib import sha256
import json
from pathlib import Path
import re
import sys

HERE = Path(__file__).resolve().parent


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def checked(path, pin):
    data = path.read_bytes()
    require(sha256(data).hexdigest() == pin, path)
    return data


def verify(jit=None):
    checked(HERE / "Layout.cs.txt", "c62e6e182822b40934e4e27eb28796fbd9211f512ea49f6c8732be1efb1b609a")
    text = checked(HERE / "full.txt", "612062cade19665e9f8af45b453bda321646462ab90082a341c52e8b75202aad").decode()
    archive = checked(HERE.parent / "slot04.json.gz", "51b370387a28a33b7063d47068078f3e3c6732a77b0384cf4f0e1b65b37c367e")
    raw = json.loads(gzip.decompress(archive))
    build = raw["pins"]["builds"]["candidate"]
    host = build["quoteBuild"]["host"]
    require(host["arch"] == "arm64" and host["runtime"] == "10.0.16" and text.startswith("10.0.16\n"), host)
    if jit:
        for path, digest in build["files"].items():
            if path.startswith("latency/jit/"):
                checked(jit / Path(path).name, digest)
    totals = dict(re.findall(r"^live (\w+) total (\d+)$", text, re.M))
    for name, method in (("Quote", "Reference"), ("Directory", "ChainReference")):
        diff = int(totals[name]) - int(totals[method])
        require(f" = {diff}\n" in text, "size mismatch")
        paired = {}
        for row in raw["rows"]:
            block, mode, rt, build_name, arm = row["key"]
            if (mode, rt, build_name) != (name.lower() + "-held", "jit", "candidate"):
                continue
            samples = row["output"].splitlines()[3:19]
            require(row["code"] == 0 and len(samples) == 16, row["key"])
            paired[block, arm] = sum(int(s.split("|")[3]) for s in samples)
        for block in range(1, 13):
            require(paired[block, "give"] - paired[block, "cs"] == diff * 16 * 8192, (name, block))
        print(name, totals[name], "-", totals[method], "=", diff, "bytes per request, 12/12 pairs")


if __name__ == "__main__":
    verify(Path(sys.argv[1]) if len(sys.argv) > 1 else None)
