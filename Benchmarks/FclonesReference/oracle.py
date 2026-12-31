"""Independent, whole-byte oracle for the bounded generated data, outside timing."""
import hashlib
import json
from collections import defaultdict
from pathlib import Path


def digest(value):
    return hashlib.sha256(json.dumps(value, separators=(",", ":")).encode()).hexdigest()


def inspect(root):
    # Group using actual bytes, not a digest or the upstream staged algorithm.
    equal = defaultdict(list)
    manifest = []
    for path in sorted(root.rglob("*")):
        if path.is_symlink() or not path.is_file():
            continue
        name = path.relative_to(root).as_posix()
        data = path.read_bytes()
        manifest.append([name, len(data), hashlib.sha256(data).hexdigest()])
        if data and not any(part.startswith(".") for part in Path(name).parts):
            equal[data].append(name)
    groups = sorted(sorted(names) for names in equal.values() if len(names) > 1)
    return groups, manifest


def check(root, report, groups, manifest, sha256):
    wanted = {name: (length, sha) for name, length, sha in manifest}
    actual = []
    for group in report["groups"]:
        names = sorted(Path(p).relative_to(root).as_posix() for p in group["files"])
        for name in names:
            length, sha = wanted[name]
            if group["file_len"] != length or (sha256 and group["file_hash"] != sha):
                raise ValueError(f"Incorrect length or SHA-256 for {name}")
        actual.append(names)
    if sorted(actual) != groups:
        raise ValueError(f"Group mismatch: expected {digest(groups)}, got {digest(sorted(actual))}")
    stats = report["header"]["stats"]
    counts = [len(g) for g in groups]
    sizes = [wanted[g[0]][0] for g in groups]
    total = sum(n * size for n, size in zip(counts, sizes))
    expected = dict(group_count=len(groups), total_file_count=sum(counts),
                    total_file_size=total, redundant_file_count=sum(counts) - len(groups),
                    redundant_file_size=total - sum(sizes), missing_file_count=0,
                    missing_file_size=0)
    if stats != expected or report["header"]["version"] != "0.35.0":
        raise ValueError(f"Unexpected version or statistics: {stats}")


def work_model(manifest, threshold, blocks):
    """Expected logical work for these fixtures only, not measured I/O or task counts."""
    lengths = [length for _, length, _ in manifest if length]
    # Each block has one singleton length and 4 prefix survivors of size 128 KiB.
    # 7 boundary pairs and one common pair also survive the prefix.
    ssd = threshold == 65536
    if threshold not in (65536, 67108864):
        raise ValueError("Unexpected suffix policy")
    prefix = len(lengths) - blocks
    prefix_bytes = sum(min(length, 4096) for length in lengths) - blocks * 4096
    suffix = (8 if ssd else 0) * blocks
    full = (13 if ssd else 14) * blocks
    full_bytes = (2 * (4096 + 4097 + 65535 + 65536 + 65537)
                  + (3 if ssd else 4) * 131072) * blocks
    return dict(selected_files=len(lengths), prefix_hashes=prefix, suffix_hashes=suffix,
                full_hashes=full, full_hash_bytes=full_bytes,
                logical_hash_bytes=prefix_bytes + suffix * 4096 + full_bytes,
                skipped_full_vs_selected=len(lengths) - full)
