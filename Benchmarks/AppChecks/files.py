"""Generated regular files and an exact, byte-based duplicate oracle."""

from collections import Counter, defaultdict
from hashlib import shake_256, sha256
import os
from pathlib import Path


def fixtures():
    files = {"empty": b"", "sub dir/empty": b"", "singleton": b"single"}
    for n in (1, 4095, 4096, 4097, 65535, 65536, 65537, 131072):
        block = shake_256(f"appchecks-{n}".encode()).digest(n)
        files[f"{n}/item"] = block
        files[f"sub dir/{n} copy"] = block
        # Same length. Defeat size, then prefix, then suffix elimination.
        for p in sorted({0, n // 2, n - 1}):
            files[f"{n}/changed-{p}"] = block[:p] + bytes([block[p] ^ 1]) + block[p + 1:]
    files["third-📦"] = files["131072/item"]
    yield "thresholds", files, {}, {}
    yield "no-match", {"a": b"x", "b": b"y", "nested/c": b"only"}, {}, {}
    # Prefix XOR suffix is symmetric. Two swapped files survive through to
    # full reads on SSD even though none of their entire contents agree.
    end = [bytes([i]) * 4096 for i in range(4)]
    swapped = {f"{i}-{j}": end[i] + bytes(57344) + end[j]
               for i, j in [(0, 1), (1, 0), (0, 2), (1, 3)]}
    yield "swapped", swapped, {}, {}
    # Multiple genuine groups in a single bucket, all sharing both ends.
    fanout = {f"branch-{i}/copy-{j}": bytes(4096) + bytes([i]) * 60000 + bytes(4096)
              for i in range(1, 5) for j in range(i)}
    yield "fanout", fanout, {}, {}
    aliases = {"a": b"twin", "peer": b"twin", "alone": b"solo",
               ".secret": b"twin", ".hidden/inside": b"twin"}
    yield "aliases", aliases, {"sub/alias": "a", "second-name": "alone"}, {"link": "a"}


def create(root, files, links, symlinks):
    root.mkdir()
    for name, data in files.items():
        path = root / name
        path.parent.mkdir(exist_ok=True, parents=True)
        with path.open("xb") as out:
            out.write(data)
    for name, target in links.items():
        path = root / name
        path.parent.mkdir(exist_ok=True, parents=True)
        os.link(root / target, path)
    for name, target in symlinks.items():
        (root / name).symlink_to(target)


def snapshot(root):
    # Byte equality alone would miss replacement of a copy with a hard link.
    state = {}
    for p in root.rglob("*"):
        s = p.lstat()
        state[p.relative_to(root)] = (s.st_dev, s.st_ino, s.st_mode, s.st_size, s.st_mtime_ns)
    return state


def check_tree(root, files, links, symlinks, before):
    if snapshot(root) != before:
        raise ValueError("Changed directory membership, file identity or metadata")
    for name, data in files.items():
        if (root / name).is_symlink() or (root / name).read_bytes() != data:
            raise ValueError(f"Changed generated file {name}")
    for name, target in links.items():
        if (root / name).is_symlink() or not (root / name).samefile(root / target):
            raise ValueError(f"Changed hard link {name}")
    for name, target in symlinks.items():
        if os.readlink(root / name) != target:
            raise ValueError(f"Changed symbolic link {name}")


def visible(files):
    return {n: b for n, b in files.items() if b and not any(p.startswith(".") for p in Path(n).parts)}


def groups(files, links):
    matches = defaultdict(list)
    for name, data in visible(files).items():
        matches[data].append(name)
    # Links to one file alone are not redundant storage.
    return sorted(sorted(names + [n for n, target in links.items() if target in names])
                  for names in matches.values() if len(names) >= 2)


def work(files, links, profile, mode):
    # Count stage eligibility for each distinct physical file, including size
    # buckets with no duplicates. Only the exact byte oracle determines matches.
    contents = list(visible(files).values())
    sizes = Counter(map(len, contents))
    threshold = 65536 if profile == "ssd" else 64 * 1024 * 1024
    prefix = Counter((len(d), d[:4096]) for d in contents)
    counts = Counter()
    stages, filters = set(), set()

    def charge(stage, size, length, key):
        counts[stage + "Files"] += 1
        counts[stage + "Bytes"] += length
        stages.add((size, stage))
        filters.add((size, stage, key))

    def combined(data):
        # Represent XOR by the unordered pair of operands, allowing for
        # cancellation of equal operands. Excludes accidental hash collisions.
        head, tail = data[:4096], data[-4096:]
        return frozenset((head, tail)) if head != tail else frozenset()

    survivors = [d for d in contents if prefix[len(d), d[:4096]] > 1]
    pairs = Counter((len(d), combined(d)) for d in survivors if len(d) >= threshold)
    for data in contents:
        n = len(data)
        if sizes[n] > 1:
            charge("prefix", n, min(n, 4096), data[:4096])
        if n < 4096 or prefix[n, data[:4096]] < 2:
            continue
        if n >= threshold:
            key = combined(data)
            charge("suffix", n, 4096, key)
            if pairs[n, key] < 2:
                continue
        charge("full", n, n, data)

    result = {stage + unit: counts[stage + unit]
              for stage in ("prefix", "suffix", "full") for unit in ("Files", "Bytes")}
    result.update(physical=len(contents), paths=len(contents) + len(links), buckets=len(sizes),
                  stages=len(stages), skippedStages=len(sizes) * 3 - len(stages),
                  cilInvocations=len(sizes) if mode == "cil" else 0,
                  cilKeepCalls=len(filters) if mode == "cil" else 0)
    return result


def report_stats(expected, files, links):
    # Upstream statistics count paths. Physical redundancy can be lower.
    sizes = [len(files[links.get(names[0], names[0])]) for names in expected]
    paths = sum(map(len, expected))
    total = sum(size * len(names) for size, names in zip(sizes, expected))
    return dict(group_count=len(expected), total_file_count=paths, total_file_size=total,
                redundant_file_count=paths - len(expected), redundant_file_size=total - sum(sizes),
                missing_file_count=0, missing_file_size=0)


def upstream(doc, root, files, links):
    if doc["header"]["version"] != "0.35.0":
        raise ValueError("Unexpected fclones version")
    actual = []
    for entry in doc["groups"]:
        names = [Path(p).relative_to(root).as_posix() for p in entry["files"]]
        for name in names:
            data = files[links.get(name, name)]
            if entry["file_len"] != len(data) or entry["file_hash"] != sha256(data).hexdigest():
                raise ValueError(f"Incorrect upstream size or file hash for {name}")
        actual.append(names)
    return actual


def check_groups(actual, expected):
    if (not isinstance(actual, list)
            or not all(isinstance(g, list) and all(isinstance(p, str) for p in g) for g in actual)
            or sorted(sorted(g) for g in actual) != expected):
        raise ValueError(f"Group mismatch: expected {expected!r}, got {actual!r}")


def controls():
    expected = [["a", "b"], ["c", "d"]]
    corrupt = {"swapped": [["a", "c"], ["b", "d"]], "missing": [["a", "b"]],
               "repeated": [["a", "b"], ["c", "c"]], "extra": expected + [["e", "f"]]}
    check_groups([["d", "c"], ["b", "a"]], expected)
    for name, actual in corrupt.items():
        try:
            check_groups(actual, expected)
        except ValueError:
            continue
        raise AssertionError(f"Undetected negative control: {name}")
    return list(corrupt)
