# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run after building Library and RequestHost in Release."""
import argparse
from functools import partial
import json
from pathlib import Path
from random import Random
from tempfile import TemporaryDirectory

from check import HERE, HOST, LIB, pack, run, serve
from expansion_check import checked_modules, unit
from substring_check import TEXT

SIZE = "TextSize.main"
CURSOR = "TextCursor.main"
BYTE_CURSOR = "ByteCursor.main"
PREVIOUS_PIN = "f998dec81c9ca33eb2872b7eb488d4b05d44be7221def689a08a9a02520fe927"
ENTRIES = ["--record-entry", SIZE, "--entry", "TextCursor.Convert"]


def byte_client(folder):
    client = folder / "ByteCursor.gv"
    client.write_text("""namespace ByteCursor;
import Give.Text;

public record BytePosition { string text; int offset; bool fromBytes; }

public int Convert(string text, int offset, bool fromBytes) {
    if (fromBytes) { return Utf8ToScalarOffset(text, offset); }
    return ScalarToUtf8Offset(text, offset);
}

public int main(BytePosition cursor) {
    return Convert(cursor.text, cursor.offset, cursor.fromBytes);
}
""")
    client.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=client.name)))
    return client


def counts(text):
    return dict(type="Counts", fields=dict(
        scalars=str(len(text)),
        utf16Units=str(len(text.encode("utf-16-le")) // 2),
        utf8Bytes=str(len(text.encode("utf-8")))))


def texts():
    yield from ("a\0é界🎸x", "", "\0", "A🎸e\u0301", "é", "e\u0301", "a\0b\r\n", "\ufeff",
                "👩🏽\u200d💻", "🇯🇵🇨🇦", "🎸🎸", "\u200d\ufe0f",
                "\x7f\x80\u07ff\u0800\ud7ff\ue000\uffff\U00010000\U0010ffff")
    rng = Random(2806)
    for _ in range(20):
        yield "".join(rng.choices("x\0ñ界\u0301🎸👩\u200d💻", k=rng.randrange(1, 18)))


def cursor(scalar, text, offset, inverse, value=None, failure=None, *, utf8=False):
    if value is not None:
        value = str(value)
    if scalar:
        fields = dict(text=text, offset=str(offset))
        if utf8:
            fields["fromBytes"] = inverse
            return BYTE_CURSOR, [dict(type="BytePosition", fields=fields)], value, failure
        fields["fromUtf16"] = inverse
        return CURSOR, [dict(type="Cursor", fields=fields)], value, failure
    name = "ByteCursor.Convert" if utf8 else "TextCursor.Convert"
    return name, [text, str(offset), inverse], value, failure


def positions(scalar, utf8=False):
    codec, width = ("utf-8", 1) if utf8 else ("utf-16-le", 2)
    case = partial(cursor, scalar, utf8=utf8)
    for text in texts():
        encoded = text.encode(codec)
        units = len(encoded) // width
        for offset in range(len(text) + 1):
            expected = len(text[:offset].encode(codec)) // width
            yield case(text, offset, False, expected)
        for offset in range(units + 1):
            try:
                expected = len(encoded[:width * offset].decode(codec))
            except UnicodeDecodeError:
                yield case(text, offset, True, failure="Contract")
            else:
                yield case(text, offset, True, expected)
        for inverse, end in [(True, units), (False, len(text))]:
            for offset in [-2147483648, -1, end + 1, 2147483647]:
                yield case(text, offset, inverse, failure="Contract")


def prefix(scalar, visits, utf8):
    text = "🎸" + "界" * 10000
    case = partial(cursor, scalar, text, utf8=utf8)
    width = 4 if utf8 else 2
    if visits == 0:
        for inverse in (False, True):
            yield case(0, inverse, 0)
            yield case(-1 if utf8 else 2147483647, inverse, failure="Contract")
    else:
        yield case(1, False, width)
        yield case(width, True, 1)
        for interior in range(1, width):
            yield case(interior, True, failure="Contract")
        yield case(2, False, failure="IterationLimit")
        yield case(width + 1, True, failure="IterationLimit")


def large(plan, route, cases):
    # Send raw UTF-8 to keep the JSON frame within the host limit.
    payload = bytearray()
    expected = []
    for i, (entry, args, value, failure) in enumerate(cases):
        frame = dict(id=str(i), entry=entry, args=args)
        payload.extend((json.dumps(frame, ensure_ascii=False) + "\n").encode())
        expected.append(dict(id=str(i), value=value, failure=failure, calls=[], publication=None))
    output = run(HOST, "--serve", plan, "--scalar", route, "--frame-bytes", str(4 << 20), payload=bytes(payload))
    if [json.loads(line) for line in output.splitlines()] != expected:
        raise AssertionError(("text unit boundary", output[:400]))
    return len(expected)


def maximum(plan):
    text = "界" * (1 << 20)
    return large(plan, SIZE, [(SIZE, [text], counts(text), None),
                              (SIZE, [text + "a"], None, "InvalidValue")])


def wide_offsets(plan):
    prefix = "🎸" * (1 << 18) + "a"
    boundary = len(prefix.encode("utf-8"))  # 1 MiB + 1
    case = partial(cursor, True, prefix + "界", utf8=True)
    return large(plan, BYTE_CURSOR, [
        case(len(prefix), False, boundary),
        case(boundary, True, len(prefix)),
        case(boundary + 1, True, failure="Contract"),
    ])


def verify(folder, previous):
    source = unit(folder, HERE / "Units.gv")
    size = unit(folder, HERE / "checks/TextSize.gv")
    cursor_client = unit(folder, HERE / "checks/TextCursor.gv")
    module = pack(folder / "units.json", "Give.Text", source)
    byte_cursor = byte_client(folder)
    clients = [size, cursor_client, byte_cursor]
    entries = [*ENTRIES, "--entry", "ByteCursor.Convert"]
    direct = run(LIB, "package", *entries, source, *clients)
    pinned = run(LIB, "package", *module, *entries, *clients)
    if direct != pinned:
        raise AssertionError("Source and pinned packages differ")
    run(LIB, "link", module[1], PREVIOUS_PIN, size, rejected=b"incorrect SHA-256 pin")
    total = 0
    if previous:
        old_plan = folder / "previous.json"
        old_plan.write_bytes(run(LIB, "package", "--module", previous, PREVIOUS_PIN,
                                 *ENTRIES, size, cursor_client))
        total += serve(old_plan, positions(False), "--checked")
        total += serve(old_plan, [(SIZE, [text], counts(text), None) for text in texts()], "--checked")
        print("PASS previous unit module", PREVIOUS_PIN)

    # Check the historical pins separately, then exercise the current helpers.
    chars, _, _ = checked_modules(folder)
    combined = pack(folder / "combined.json", *chars, "Give.Text", *TEXT, source)
    expanded = run(LIB, "package", *combined, *chars, *entries, *clients)
    if expanded != run(LIB, "package", *chars, *entries, *TEXT, source, *clients):
        raise AssertionError("Combined source and pinned packages differ")
    for kind, data, route in [
        ("source", direct, None), ("pinned", pinned, None), ("combined", expanded, None),
        ("size", run(LIB, "link", *module[1:], size), SIZE),
        ("cursor", run(LIB, "link", *module[1:], cursor_client), CURSOR),
        ("bytes", run(LIB, "link", *module[1:], byte_cursor), BYTE_CURSOR),
    ]:
        plan = folder / (kind + ".plan.json")
        plan.write_bytes(data)
        flags = ["--scalar", route] if route else []
        for mode in (["--checked"], ["--workers", "2"]):
            if route in (None, SIZE):
                total += serve(plan, [(SIZE, [text], counts(text), None) for text in texts()], *flags, *mode)
            for target in (CURSOR, BYTE_CURSOR):
                if route not in (None, target):
                    continue
                utf8 = target == BYTE_CURSOR
                total += serve(plan, positions(bool(route), utf8), *flags, *mode)
                for limit in (0, 1):
                    total += serve(plan, prefix(bool(route), limit, utf8), *flags, *mode,
                                   "--iteration-limit", str(limit))
        if route == SIZE:
            total += maximum(plan)
        if route == BYTE_CURSOR:
            total += wide_offsets(plan)
        print("PASS", kind, flush=True)
    print("PASS", total, "unit and offset replies, original pins unchanged")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--previous", type=Path, help="Archived four-function Units.gv module")
    args = parser.parse_args()
    with TemporaryDirectory() as tmp:
        verify(Path(tmp), args.previous.resolve() if args.previous else None)
