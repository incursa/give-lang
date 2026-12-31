"""Generated whole-application control. Read a gzip file and report decoded bytes and digest."""
import gzip
import hashlib
import json
import sys
from pathlib import Path


def verify(mode, path):
    h = hashlib.sha256()
    size = 0
    if mode == "buffered":
        data = gzip.decompress(path.read_bytes())
        h.update(data)
        size = len(data)
    elif mode == "stream":
        with gzip.open(path, "rb") as stream:
            while block := stream.read(65536):
                h.update(block)
                size += len(block)
    else:
        raise ValueError("expected buffered or stream")
    return dict(decoded=size, digest=h.hexdigest())


if __name__ == "__main__":
    print(json.dumps(verify(sys.argv[1], Path(sys.argv[2])), separators=(",", ":")))
