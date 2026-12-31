"""Fixed inputs and independent scalar models. No generated plans or runtime dependencies."""
from dataclasses import dataclass
import hashlib
import re
import struct


@dataclass(frozen=True)
class Case:
    family: str
    name: str
    queries: int
    data: bytes

    @property
    def sha(self):
        return hashlib.sha256(self.data).hexdigest()

    @property
    def file(self):
        return self.family + "-" + self.name + ".bin"


def frame(i, hit):
    n = 36 + (i * 37 % 221)
    high = 5 + (i * 7 % 28) if hit else i % 5
    return struct.pack("<I", n) + b"head" + bytes([224]) * high + bytes([223]) * (n - 4 - high)


def dispatch(i, span):
    return struct.pack("<IBBH", i, i % 16, 3 * (1 & (i // span)), 0) + bytes([i % 251]) * 248


def cases():
    codes = (100, 200, 304, 399, 400, 404, 499, 500, 503, 599)
    records = [str(codes[(i * 17 + i // 11) % len(codes)]).encode() for i in range(32768)]
    yield Case("Http", "compact", 8, b"".join(s + b"\n" for s in records))
    yield Case("Http", "paths", 8, b"".join(s + b" /" + b"p" * (i % 251) + b"\n" for i, s in enumerate(records)))
    yield Case("Http", "bounds", 0, b"100\r\n399\n400\n499\n500\n599")
    yield Case("Http", "empty", 0, b"")
    yield Case("Http", "bad-first", 0, b"099\n700\n")
    yield Case("Http", "bad-late", 0, b"200 ok\n" * 5000 + b"600\nx\n")
    for name, step, queries in (("dense", 2, 256), ("sparse", 64, 8)):
        values = [i * 13 + 1 if i % step == 0 else -(i % 37) for i in range(1, step * 256 + 1)]
        yield Case("Settlement", name, queries, b"".join(b"%d\n" % x for x in values) + b"@\n")
    yield Case("Settlement", "overflow", 0, b"-1\n8\n126322568\n@\n")
    yield Case("Settlement", "malformed", 0, b"-1\n8\n@\n126322568\n")
    yield Case("Settlement", "bounds", 0, b"-2147483648\n0\n1\n126322567")
    yield Case("Settlement", "out-of-range", 0, b"2147483648\n1\n")
    yield Case("Settlement", "empty", 0, b"")
    for name, step, queries in (("dense", 2, 64), ("sparse", 32, 4)):
        payload = b"".join(frame(i, (i + 1) % step == 0) for i in range(128 * step))
        yield Case("Alerts", name, queries, payload + b"\x01")
    prefix = frame(7, True) + frame(8, True)
    yield Case("Alerts", "header", 0, prefix + b"\x04")
    yield Case("Alerts", "payload", 0, prefix + frame(10, True)[:-1])
    yield Case("Alerts", "slice", 0, prefix + struct.pack("<I", 3) + b"bad\x01")
    yield Case("Alerts", "sink", 0, prefix + frame(10, True) + b"\x01")
    yield Case("Alerts", "oversize", 0, prefix + struct.pack("<I", 257))
    yield Case("Alerts", "empty", 0, b"")
    for name, span in (("rare", 512), ("dense", 16)):
        yield Case("Dispatch", name, 4, b"".join(dispatch(i, span) for i in range(4096)))
    for name in ("decision", "commit"):
        yield Case("Dispatch", name, 0, b"".join(dispatch(i, 16) for i in range(37)))
    yield Case("Dispatch", "partial", 0, b"".join(dispatch(i, 16) for i in range(37)))
    yield Case("Dispatch", "empty", 0, b"")


def oracle(case):
    data, family = case.data, case.family
    trace = []
    digest = 14695981039346656037

    def fold(n):
        nonlocal digest
        digest = (digest ^ n) * 1099511628211 % 2**64

    error = "ok"
    items = consumed = calls = outputs = value = extra = 0
    if family in ("Http", "Settlement"):
        bins, accepted, total = [0, 0, 0], 0, 0
        for line in data.splitlines(keepends=True):
            start = consumed
            consumed += len(line)
            items += 1
            payload = line.rstrip(b"\r\n")
            if family == "Http":
                if not re.fullmatch(rb"[1-5][0-9]{2}( .*)?", payload):
                    error = f"At byte {start}: Expected 100..599."
                    break
                status = int(payload[:3])
                bins[(status >= 400) + (status >= 500)] += 1
            else:
                if not re.fullmatch(rb"0|-?[1-9][0-9]*", payload) or not -2**31 <= int(payload) < 2**31:
                    error = f"At byte {start}: Expected a canonical signed 32-bit decimal integer."
                    break
                x = int(payload)
                if x > 0:
                    if 17 * x + 5 >= 2**31:
                        error = "overflow"
                        break
                    total += 17 * x + 5
                    accepted += 1
                    if accepted == 256:
                        break
        if error == "ok":
            outputs, value, extra = bins if family == "Http" else (0, total, 0)
    elif family == "Alerts":
        while outputs < 128:
            start = consumed
            header = data[start:start+4]
            calls += 1
            consumed += len(header)
            if not header:
                break
            if len(header) < 4:
                calls += 1
                error = f"Incomplete packet header at byte offset {start}. EOF at byte offset {consumed}."
                break
            n = int.from_bytes(header, "little")
            if n > 256:
                error = f"Packet length {n} exceeds maximum 256 at byte offset {start}."
                break
            body = data[consumed:consumed+n]
            calls += (len(body) + 16) // 17
            consumed += len(body)
            if len(body) < n:
                calls += 1
                error = f"Incomplete packet payload at byte offset {start+4}. EOF at byte offset {consumed}."
                break
            index = items
            items += 1
            if n < 36:
                error = f"Slice exceeds payload at segment {index}."
                break
            score = sum(x >= 224 for x in body[4:36]) * 3
            if score >= 15:
                if case.name == "sink" and outputs == 2:
                    error = "sink"
                    break
                outputs += 1
                trace.append(f"{index}:{score}")
                fold(index)
                fold(score)
    else:
        history = [0] * 16
        for base in range(0, len(data), 4096):
            rows = [data[i:i+256] for i in range(base, min(base + 4096, len(data)), 256)]
            items += len(rows)
            tags = []
            for row in rows:
                calls += 1
                if case.name == "decision" and calls == 21:
                    error = "decision"
                    break
                key, state = row[4:6]
                tags.append(int(history[key] != state))
                history[key] = state
            if error != "ok":
                break
            extra += sum(tags)
            for row, tag in zip(rows, tags):
                if case.name == "commit" and outputs == 20:
                    error = "commit"
                    break
                value = 2 * outputs + tag
                trace.append(f"{tag}:{value}")
                outputs += 1
                fold(tag)
                body = row if tag else row[:8]
                consumed += len(body)
                for b in body:
                    fold(b)
            if error != "ok":
                break
    return "|".join(map(str, (error, items, consumed, calls, outputs, value, extra, digest))), ",".join(trace)
