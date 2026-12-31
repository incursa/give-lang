"""Deterministic, independent regular files. Never populate an existing tree."""
import argparse
import hashlib
from pathlib import Path


SCALES = {"small": 1, "mixed": 32, "medium": 128}


def payload(key, length):
    return hashlib.shake_256(("fclones-r19/" + key).encode("ascii")).digest(length)


def generate(root, scale):
    count = SCALES[scale]
    root.mkdir(parents=True, exist_ok=False)
    for i in range(count):
        folder = root / f"d{i:04d}"
        folder.mkdir()
        child = folder / "sub dir"
        child.mkdir()

        def put(name, data):
            with (folder / name).open("xb") as out:
                out.write(data)

        def data(tag, length):
            return payload(f"{i}/{tag}", length)

        # Isolated size, then same-size files eliminated by prefix.
        put("unique-length", data("single", 7000 + i))
        for j in range(4):
            put(f"unique-prefix-{j}", data(f"prefix-{j}", 8192))
        # Just below, at and above the content and SSD suffix boundaries.
        for n in (1, 4095, 4096, 4097, 65535, 65536, 65537):
            block = data(str(n), n) if n != 1 else bytes([i])
            put(f"{n}.bin", block)
            put(f"sub dir/{n}.copy", block)
        # Shared prefix, shared suffix, or both. Only the first two are equal.
        prefix = data("head", 4096)
        body = data("body", 122880)
        suffix = data("tail", 4096)
        put("original", prefix + body + suffix)
        put("sub dir/copy", prefix + body + suffix)
        put("different-tail", prefix + body + data("tail2", 4096))
        put("different-head", data("head2", 4096) + body + suffix)
        put("different-body", prefix + data("body2", 122880) + suffix)
        # A hot group spanning folders and many small files to stress traversal.
        put("common", payload("hot", 1024))
        put("sub dir/common", payload("hot", 1024))
        for j in range(32):
            put(f"tiny-{j:02d}", data(f"tiny-{j}", 512))
        put("empty", b"")
        put("sub dir/empty", b"")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("scale", choices=SCALES)
    parser.add_argument("root", type=Path)
    args = parser.parse_args()
    generate(args.root, args.scale)
