"""Review offered-load process outputs offline. No service launches or timer calls."""
from datetime import datetime
import gzip
import hashlib
import json
from pathlib import Path
import sys

from oracle import BLOCKS, inspect, paired, require, schedule

SCHEMA = "give.service-load.v1"
ORDER = tuple(schedule())


def encode(obj):
    return json.dumps(obj, allow_nan=False, separators=(",", ":"), sort_keys=True).encode() + b"\n"


def digest(data):
    return hashlib.sha256(data).hexdigest()


def stamp(utc):
    value = datetime.fromisoformat(utc)
    require(value.utcoffset() is not None and value.utcoffset().total_seconds() == 0, "UTC")
    return value


def observe(row, key):
    require(row["key"] == list(key) and row["code"] == 0 and not row["stderr"], "launch failed or out of order")
    require(stamp(row["start"]) <= stamp(row["end"]), "clock step")
    return inspect(row["stdout"], *key[1:])


def review(records, manifest_sha):
    meta = next(records)
    require(meta["schema"] == SCHEMA and digest(encode(meta["manifest"])) == manifest_sha, "manifest")
    require(meta["manifest"]["order"] == digest(encode(ORDER)), "schedule")
    require(len(meta["host"]) == BLOCKS and all(x["before"] and x["after"] for x in meta["host"]), "host")
    data, last = {}, None
    for key, row in zip(ORDER, records, strict=True):
        require(last is None or last <= stamp(row["start"]), "clock or process overlap")
        data[key] = observe(row, key)
        last = stamp(row["end"])
    return dict(processes=[dict(key=k, **v) for k, v in data.items()],
                contrasts=[dict(mode=m, deployment=rt, reference=a, metrics=p) for m, rt, a, p in paired(data)])


def replay(path, raw_sha, manifest_sha):
    with path.open("rb") as stream:
        h = hashlib.sha256()
        for chunk in iter(lambda: stream.read(1048576), b""):
            h.update(chunk)
        require(h.hexdigest() == raw_sha, "archive SHA")
    with gzip.open(path) as stream:
        return review((json.loads(line) for line in stream), manifest_sha)


if __name__ == "__main__":
    print(json.dumps(replay(Path(sys.argv[1]), sys.argv[2], sys.argv[3]), indent=2))
