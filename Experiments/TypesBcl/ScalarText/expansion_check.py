# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build Library, RequestHost and RecordRunner in Release, then run python3 -B expansion_check.py."""
from functools import partial
from hashlib import sha256
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from check import HERE, LIB, ROOT, SOURCES, pack, run, serve
from substring_check import LINK, TEXT

RUNNER = ROOT / "Experiments/RecordRunner/bin/Release/net10.0/RecordRunner.dll"
# Use the pre-transform modules and original one-search client with the Give computation schema.
CHARS_PIN = "6dbaa206d6c46c2537d19b86375289ba43c5abb3de97825894d9aa5209089561"
TEXT_PIN = "49fa85ceecdc42df8a961a9a614108941cade2c8af9db19f9450b96127e2b148"
SCALAR_PIN = "e02971b698610097ee041f1948cedad0a400600802a9c91274585dd726b0b79a"


def project(source):
    source.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=source.name)))
    return source


def unit(folder, source):
    copied = folder / source.name
    copied.write_bytes(source.read_bytes())
    return project(copied)


def checked_modules(folder):
    units = [unit(folder, src) for src in SOURCES[:2]]
    chars = pack(folder / "characters.json", "Give.Characters", *units)
    # Preserve the input to TEXT_PIN independently of edits to the shipped helper.
    fixture = unit(folder, HERE / "checks/original/Substring.gv")
    original = pack(folder / "original.json", *chars, "Give.Text", *SOURCES[2:], fixture)
    if (chars[2], original[2]) != (CHARS_PIN, TEXT_PIN):
        raise AssertionError(("module bytes changed", chars[2], original[2]))
    text = pack(folder / "text.json", *chars, "Give.Text", *TEXT)
    if run(LIB, "pack", *chars, "Give.Text", *TEXT) != text[1].read_bytes():
        raise AssertionError("Give.Text module is not reproducible")
    run(LIB, "link", *chars, text[1], TEXT_PIN, LINK, rejected=b"incorrect SHA-256 pin")
    scalar = run(LIB, "link", *chars, *original[1:], LINK)
    if sha256(scalar.rstrip(b"\r\n") + b"\n").hexdigest() != SCALAR_PIN:
        raise AssertionError("Small Find.main plan changed")
    # Adding an unrelated measure must leave the original search plan alone.
    extra = folder / "Measures.gv"
    extra.write_text("namespace Give.Text;\npublic int Utf16Count(string value) { return Length(value); }\n")
    extended = pack(folder / "extended.json", *chars, "Give.Text", *SOURCES[2:], fixture,
                    project(extra))
    if run(LIB, "link", *chars, *extended[1:], LINK) != scalar:
        raise AssertionError("Unrelated units changed the original Find.main plan")
    current = run(LIB, "link", *chars, *text[1:], LINK)
    if run(LIB, "link", *chars, *text[1:], LINK) != current:
        raise AssertionError("Current Find.main plan is not reproducible")
    return chars, original, text


def build(folder, chars, text, transform):
    args = [LIB, "link", *chars, *text[1:]]
    client = unit(folder, HERE / "checks/Expansion.gv")
    bad = "0" * 64
    run(LIB, "link", *chars[:2], bad, *text[1:], client, rejected=b"incorrect SHA-256 pin")
    run(LIB, "link", *chars, text[1], bad, client, rejected=b"incorrect SHA-256 pin")
    run(LIB, "link", *text[1:], client, rejected=b"Missing pinned module 'Give.Characters'")
    query = "Query.text.text.needle.text.start.int"
    matches = "Matches.firstFromStart.int.present.bool.last.int"
    nested = unit(folder, HERE / "checks/NestedFind.gv")
    # RecordRunner accepts 1 MiB of JSON. Double the search text inside Give.
    doubled = folder / "Doubled.gv"
    doubled.write_text(nested.read_text(encoding="utf-8").replace(
        "query.text,", "query.text + query.text,"), encoding="utf-8")
    project(doubled)
    clients = [
        (client, query, matches, transform),
        (nested, f"Request.tag.text.query.({query})", f"Reply.tag.text.matches.({matches})", transform),
        (doubled, f"Request.tag.text.query.({query})", f"Reply.tag.text.matches.({matches})", transform),
    ]
    if not transform:
        pair = unit(folder, HERE / "checks/SearchPair.gv")
        pattern = "Pattern.needle.text.start.int"
        clients.append((pair, f"Request.text.text.left.({pattern}).right.({pattern})",
                        f"Reply.left.({matches}).right.({matches})", True))
    plans = []
    for source, incoming, outgoing, retained in clients:
        data = run(*args, source)
        model = json.loads(data)
        schema = "give.transform.v2" if retained else "give.scalar.v18"
        if model["schema"] != schema or run(*args, source) != data:
            raise AssertionError(("expected reproducible plan", source.name, schema))
        if retained:
            package = model["package"]
            result, = package["recordResults"]
            if (model["recordInput"] != "record." + incoming or package["exports"] != [result["name"]] or
                    result["output"].partition("@")[0] != "record." + outgoing):
                raise AssertionError(("unexpected public record boundary", source.name, result))
        else:
            export, = [item for item in model["body"]["exports"] if item["name"] == "main"]
            body = export["plan"]
            steps = [step["activity"] for step in body["steps"]]
            inputs = [step["type"] for step in steps if step["form"] == "argument"]
            result = steps[body["result"] - 1]
            if (inputs != ["record." + incoming] or
                    result["name"] != "PublishRecord" or result["type"] != "record." + outgoing):
                raise AssertionError(("unexpected scalar record boundary", source.name, inputs, result))
        plan = folder / (source.stem + ".plan.json")
        plan.write_bytes(data)
        plans.append(plan)
    return plans


def record(kind, **fields):
    return dict(type=kind, fields=fields)


def encode(value):
    return json.dumps(value, ensure_ascii=False).encode("utf-8")


def check_result(transform, plan, text, needle, start, tag=None, *, copies=1):
    query = record("Query", text=text, needle=needle, start=str(start))
    request = query if tag is None else record("Request", tag=tag, query=query)
    text *= copies
    # Reject out-of-domain offsets before Python can normalize them.
    expected = reply(text, needle, start, tag) if 0 <= start <= len(text) else None
    check_request(transform, plan, request, expected)


def check_request(transform, plan, request, expected):
    payload = encode(request)
    failure = "Contract" if expected is None else None
    if transform:
        outcome = json.loads(run(RUNNER, "--transform-outcome", plan, "-", payload=payload))
        if outcome != dict(failure=failure):
            raise AssertionError((request, outcome))
    else:
        # Scalar plans report the typed outcome through the request host.
        serve(plan, [("Find.main", [request], expected, failure)],
              "--scalar", "Find.main", "--checked", "--frame-bytes", str(4 << 20))
    if failure:
        run(RUNNER, plan, "-", payload=payload, rejected=b"Give requirement failed")
        return
    result = json.loads(run(RUNNER, plan, "-", payload=payload))
    # JSON true and 1 compare equal as Python values. Check their wire types too.
    if json.dumps(result, sort_keys=True) != json.dumps(expected, sort_keys=True):
        raise AssertionError((request, result, expected))


def reply(text, needle, start, tag):
    matches = record("Matches", firstFromStart=str(text.find(needle, start)),
                     present=needle in text, last=str(text.rfind(needle)))
    return matches if tag is None else record("Reply", tag=tag, matches=matches)


def verify_pair(plan):
    cases = [
        ("🎸ababa", ("aba", 2), ("🎸a", 0)),
        ("aaaaaa", ("aaa", 4), ("aa", 2)),
        ("e\u0301\0é", ("\0é", 0), ("e\u0301", 1)),
        ("", ("", 0), ("xx", 0)),
        ("ab", ("", -1), ("ab", 0)),
        ("🎸", ("🎸", 0), ("", 2)),
    ]
    for text, left, right in cases:
        patterns = {side: record("Pattern", needle=needle, start=str(start))
                    for side, (needle, start) in (("left", left), ("right", right))}
        request = record("Request", text=text, **patterns)
        expected = None
        if all(0 <= start <= len(text) for _, start in (left, right)):
            expected = record("Reply", left=reply(text, *left, None), right=reply(text, *right, None))
        check_request(True, plan, request, expected)
    print("PASS", len(cases), "paired searches in a current record transform")


def verify_cases(folder, chars, text_module, *, transform):
    flat, nested, doubled, *extra = build(folder, chars, text_module, transform)
    check = partial(check_result, transform)
    cases = [
        ("", "", 0), ("", "x", 0), ("aaabaaa", "aaa", 2), ("ababa", "aba", 1),
        ("🎸ababa", "aba", 4), ("🎸🍏é", "🍏", 1), ("e\u0301", "é", 0),
        ("x👩\u200d💻👩\u200d💻", "\u200d💻", 3), ("a\0b\0c", "\0b\0", 1),
        ("界🎸", "", 2), ("abc", "", -1), ("🎸", "🎸", 2), ("abc", "", 2147483647),
    ]
    for text, needle, start in cases:
        check(flat, text, needle, start)
    check(nested, "🎸ababa", "aba", 2, tag="request\0é")
    check(nested, "aaaa", "aa", 3, tag="🎸")
    check(nested, "", "", -2147483648, tag="invalid")

    check(doubled, "ba", "ab", 0, tag="join", copies=2)
    if not transform:
        pair, = extra
        verify_pair(pair)
        check(doubled, "\u754c" * 174763 + "\U0001f3b8", "\U0001f3b8", 0, tag="wide", copies=2)
        # Only the full-text searches see the match across the join.
        half = "界" * 174763 + "🎸"
        check(doubled, half, "🎸界", len(half), tag="crossing", copies=2)
        check(doubled, "🎸a" + "界" * 174763, "🎸a", 0, tag="wide-start", copies=2)

    # Bad framing is rejected before running Give, even with an invalid offset.
    wrong = record("Wrong", text="a", needle="", start="-1")
    for plan, request in [(flat, wrong), (nested, record("Request", tag="bad", query=wrong))]:
        flags = ["--transform-outcome"] if transform else []
        run(RUNNER, *flags, plan, "-", payload=encode(request),
            rejected=b"Expected the declared record type and exact field set")
    print("PASS", len(cases) + (4 if transform else 7), "transform" if transform else "scalar",
          "flat and nested record searches, values and outcomes")


def verify(folder):
    chars, original, text = checked_modules(folder)
    verify_cases(folder, chars, original, transform=True)
    verify_cases(folder, chars, text, transform=False)
    print("PASS module and scalar bytes, wrong and missing pins, deterministic links, malformed inputs")


if __name__ == "__main__":
    with TemporaryDirectory() as tmp:
        verify(Path(tmp))
