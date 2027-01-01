"""Deterministic input bytes, work counts and event-order oracles."""
import base64
import re
import struct

from fixtures import Case

OFFSET = 14695981039346656037
PRIME = 1099511628211


def cases():
    for family, controls in (("directory", ["third", "held-fault"]),
                             ("balance", ["both", "right-held", "left-held-both", "right-held-both"])):
        for name in ["cached", "fresh", "held", "first", "second", "cancel", *controls]:
            timed = name in ("cached", "fresh", "held")
            data = b"".join(struct.pack("<i", i + 1) for i in range(2048 if timed else 5))
            yield Case("Flows", f"{family}-{name}", int(timed), data)
    for name, size in (("repeat", 16), ("unique", 4096)):
        words = ["  " + ("café", "日本", "🟢", "π")[i % 4] + f"-{i*773 % size:04d}\t\r\n"
                 for i in range(4096)]
        yield Case("Flows", "labels-" + name, 4, "".join(words).encode())
    for name, data in [("empty", b""), ("invalid", b"ok\n\xff\nworse\x80"),
                       ("whitespace", "\t\ufeff雪\r\n\u00a0\rA\n A \n".encode()),
                       ("oversize", bytes(1048577))]:
        yield Case("Flows", "labels-" + name, 0, data)


def labels(data):
    output, status, h = b"", "ok", OFFSET
    if len(data) > 1048576:
        status = "Value exceeds 1048576 units."
    else:
        try:
            rows = re.split(r"\r\n?|\n", data.decode())
            clean = {row.strip(" \t\ufeff\u00a0") for row in rows} - {""}
            output = "\n".join(sorted(clean, key=lambda s: s.encode("utf-16-be"))).encode()
        except UnicodeDecodeError:
            status = "Invalid UTF-8 bytes."
    for byte in output:
        h = (h ^ byte) * PRIME % 2**64
    return f"{status}|{len(data)}|0|0|0|0|{len(output)}|{h}", base64.b64encode(output).decode()


def oracle(case):
    family, mode = case.name.split("-", 1)
    if family == "labels":
        return labels(case.data)
    chain = family == "directory"
    held = {"held": 1, "held-fault": 1, "left-held-both": 1, "right-held": 2, "right-held-both": 2}.get(mode)
    at_three = {"first": [1], "second": [2], "third": [3], "held-fault": [1],
                "left-held-both": [1, 2], "right-held-both": [1, 2], "both": [1, 2]}.get(mode, [])
    trace = []
    counts = [0] * 6
    h = OFFSET
    status = "ok"

    def event(tag, n):
        nonlocal h
        trace.append(f"{tag}{n}")
        h = ((h ^ ord(tag)) * PRIME ^ n) * PRIME % 2**64

    def issue(stage, arg):
        counts[stage] += 1
        event("ABC"[stage-1], arg)

    def complete(stage, value):
        if stage == held:
            counts[4] += 1
            event("R", stage)
        if stage in failures:
            event("!", stage)
        else:
            event("abc"[stage-1], value)

    for (account,) in struct.iter_unpack("<i", case.data):
        counts[0] += 1
        if mode == "cancel":
            status = "cancelled"
            break
        failures = at_three if counts[0] == 3 else []
        a = account + 17
        b = (a if chain else account) * 3 + 11
        issue(1, account)
        if chain:
            complete(1, a)
            if 1 not in failures:
                issue(2, a)
                complete(2, b)
                if 2 not in failures:
                    issue(3, b)
                    complete(3, b + 101)
            result = b + 101
        else:
            if held != 1:
                complete(1, a)
            issue(2, account)
            complete(2, b)
            if held == 1:
                complete(1, a)
            result = a + b
        if failures:
            status = "+".join(["first", "second", "third"][i-1] for i in failures)
            break
        counts[5] += 1
        event("O", result)
    return "|".join(map(str, (status, *counts, h))), ",".join(trace)
