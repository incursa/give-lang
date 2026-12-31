import json
from pathlib import Path
import subprocess
import sys

dll, root = map(Path, sys.argv[1:])
source = root / "generated.log"
if {p.stem for p in dll.parent.glob("*.dll")} != {"LogScan", "Monad.Runtime", "RecordPipeline", "RecordBcl"}:
    raise RuntimeError("Unexpected deployment dependencies")


def run(data, valid=True):
    source.write_bytes(data)
    p = subprocess.run(["dotnet", dll, source, "--trace"], capture_output=True, timeout=30)
    stream = subprocess.run(["dotnet", dll, source], capture_output=True, timeout=30)
    if (stream.returncode != p.returncode or
            (valid and json.loads(stream.stdout) != dict(json.loads(p.stdout), trace=None)) or
            (not valid and stream.stdout)):
        raise ValueError("Streaming and stable results disagree")
    if not valid:
        if p.returncode != 1 or p.stdout:
            raise ValueError("Malformed record accepted")
        return
    if p.returncode:
        raise ValueError(p.stderr)
    x = json.loads(p.stdout)
    expected = [0, 0, 0]
    for line in data.splitlines():
        n = int(line[:3])
        expected[0 if n < 400 else 1 if n < 500 else 2] += 1
    if [x[k] for k in ("other", "client", "server")] != expected:
        raise ValueError("Category mismatch")
    return x


for n in [0, 1, 1023, 1024, 1025, 150000]:
    result = run(b"".join(b"%d example\r\n" % (100 + i % 500) for i in range(n)))
events = result["trace"]["Events"]
if sum(e["Count"] for e in events if e["Kind"] == "index") != 150000:
    raise ValueError("Missing records")
Path("tmp/logscan-trace.json").write_text(json.dumps(result["trace"], indent=2))
run(b"399\n400 message\n499\n500\n599")
run(b"200 " + b"X" * 300000 + b"\n500")
for bad in [b"099", b"600", b"\n", b"123x", b"1234", b"200\n50", b"200\n\n"]:
    run(bad, False)
print("PASS 8 generated logs, 7 malformed inputs and ordered index coverage")

# Cross both a one-MiB block boundary and the former preload ceiling.
with source.open("wb") as f:
    for _ in range(33):
        f.write(b"404 " + b"X" * ((1 << 20) - 6) + b"\r\n")
    f.write(b"502")
report = json.loads(subprocess.check_output(["dotnet", dll, source], timeout=30))
if report != dict(other=0, client=33, server=1, trace=None):
    raise ValueError("Large streaming result mismatch")
source.write_bytes(b"200 " + b"x" * ((1 << 20) - 4) + b"\n")
bad = subprocess.run(["dotnet", dll, source], capture_output=True, timeout=30)
if bad.returncode != 1 or bad.stdout:
    raise ValueError("Oversize record accepted")
print("PASS 33 MiB plus final record, oversized line rejected")
