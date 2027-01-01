# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Independently reproduce the streamed data digests and ordered deployment pins."""
import hashlib
import json
import sys
from pathlib import Path


def verify(report):
    mib = 1 << 20
    for name, value, size in (("a", 65, 4), ("b", 66, 16), ("c", 67, 4)):
        h = hashlib.sha256()
        block = bytes([value, value + 10]) * 32768
        for _ in range(size * 16):
            h.update(block)
        if report[name] != {"Length": size * mib, "Sha256": h.hexdigest()}:
            raise ValueError(f"bad blob {name}")
    for key, pin in (("readers", "pin"), ("edited", "nextPin")):
        h = hashlib.sha256(b"FrozenReads/shared-pool/1\0")
        for digest in report[key]:
            h.update(bytes.fromhex(digest))
        if h.hexdigest() != report[pin]:
            raise ValueError("wrong pool commitment")
    if [a != b for a, b in zip(report["readers"], report["edited"], strict=True)] != [True, True, False, False, False]:
        raise ValueError("unexpected invalidation set")
    for key, added, retired, changed in (("initial", 20, 0, 0), ("update", 4, 4, 2)):
        if report[key] != dict(Plans=5, Bindings=5, Blobs=2, Referenced=40*mib+1,
                               Stored=20*mib, BuildBytes=added*mib, Overlap=(20+retired)*mib,
                               RetiredBytes=retired*mib, Invalidations=changed):
            raise ValueError("wrong accounting")
    print("PASS three payloads, both commitments and update accounting")


if __name__ == "__main__":
    row, status = Path(sys.argv[1]).read_text(encoding="utf-8").splitlines()
    if status != "PASS shared frozen bytes":
        raise ValueError("incomplete pool test")
    verify(json.loads(row))
