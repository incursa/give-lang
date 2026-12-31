"""Lossless offline audit of all 148 cold processes. No path to a deployed runtime."""
import gzip
import json
from pathlib import Path
import sys

import admission30 as a
from deploy import HERE, digest, encode, guard, require, sha, write

RAW = "5327f3491b391a1124a96db8d65a1fc6b0366611d1869159e76919e3ac1024ec"
PAYLOAD = "d3be04d6dc8b93a4a23016f08aa1f3858449b9aec30e3b642f75664bad8a00b6"


def pack(raw, out):
    require(digest(raw) == RAW, "original archive")
    data = json.loads(gzip.decompress(raw.read_bytes()))
    require(sha(encode(data)) == PAYLOAD, "original payload")
    a.validate(data)
    outputs = {}
    for rows in data["checks"].values():
        for row in rows:
            text = row.pop("output")
            key = sha(text.encode())
            outputs[key] = text
            row["outputSha256"] = key
    write(out, gzip.compress(encode(dict(data=data, outputs=outputs)), mtime=0))


def replay():
    bundle = json.loads(gzip.decompress((HERE / "cold30.json.gz").read_bytes()))
    data, outputs = bundle["data"], bundle["outputs"]
    seen = set()
    for rows in data["checks"].values():
        for row in rows:
            key = row.pop("outputSha256")
            require(sha(outputs[key].encode()) == key, "output pin")
            row["output"] = outputs[key]
            seen.add(key)
    require(seen == outputs.keys() and sha(encode(data)) == PAYLOAD, "cold archive drift")
    a.validate(data)
    return data


if __name__ == "__main__":
    guard()
    if len(sys.argv) > 1:
        _, raw, out = sys.argv
        pack(Path(raw), Path(out))
    else:
        checks = replay()["checks"]
        for group, rows in checks.items():
            print(group, len(rows), "processes", len(rows[0]["output"].splitlines()) - 1,
                  "controls", "18 traces and 18 plain")
        print("verified", PAYLOAD)
