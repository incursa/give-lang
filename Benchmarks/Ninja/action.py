"""One generated graph action, invoked only by Ninja."""
import os
from pathlib import Path
import sys

target = Path(sys.argv[1])


def event(state):
    # One small O_APPEND write per record, shared only by local child processes.
    with open(os.environ["BENCH_TRACE"], "ab", buffering=0) as stream:
        line = f"{target.name} {state}\n".encode("ascii")
        if stream.write(line) != len(line):
            raise OSError("short trace write")


event("start")
if os.environ.get("BENCH_FAIL") == target.name:
    event("failed")
    sys.exit("injected failure before publication")

values = [int(Path(name).read_bytes()) for name in sys.argv[2:]]
if target.name == "common":
    value, = values
elif target.name == "right":
    a, b = values
    value = a * b
elif target.name in ("left", "total"):
    a, b = values
    value = a + b
else:
    raise ValueError("unknown target")

data = f"{value}\n".encode("ascii")
if target.exists() and target.read_bytes() == data:
    event("unchanged")
else:
    staging = target.with_suffix(".new")
    staging.write_bytes(data)
    staging.replace(target)
    event("published")
