# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare actual Give consumers with Python scalar string operations."""
from hashlib import sha256
import json
from pathlib import Path
from random import Random
import subprocess
from tempfile import TemporaryDirectory
from unicodedata import category

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
CHARS = HERE.parent / "Characters"
LIB = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
HOST = ROOT / "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll"
SOURCES = [CHARS / "Characters.gv", CHARS / "Search.gv", HERE / "Ordinal.gv", HERE / "Fields.gv"]
CLIENTS = [HERE / "Labels.gv", HERE / "checks/Caller.gv"]
ROOTS = ["--record-entry", "Labels.Parse", "--record-entry", "Caller.Parts"]
for fn in ("Starts", "Ends", "WithoutFirst", "WithoutLast", "Clean", "Head"):
    ROOTS.extend(["--entry", "Caller." + fn])


def run(*args, payload=b"", rejected=None):
    proc = subprocess.run(["dotnet", *args], cwd=ROOT, input=payload,
                          capture_output=True, timeout=120)
    if rejected is not None:
        if proc.returncode != 1 or proc.stdout or rejected not in proc.stderr:
            raise AssertionError((args, proc.returncode, proc.stderr[:400]))
    elif proc.returncode:
        raise RuntimeError((args, proc.returncode, proc.stderr[:400]))
    return proc.stdout


def trim(text):
    # Python str.strip also strips U+001C..U+001F, outside White_Space.
    def space(c):
        return category(c).startswith("Z") or ord(c) in (9, 10, 11, 12, 13, 133)
    start, stop = 0, len(text)
    while start < stop and space(text[start]):
        start += 1
    while start < stop and space(text[stop - 1]):
        stop -= 1
    return text[start:stop]


def parts(text, sep):
    first, found, rest = text.partition(sep)
    return dict(type="Result", fields=dict(found=bool(found), before=first, after=rest))


def label(text):
    body = trim(text).removeprefix("tag:").removesuffix(";")
    key, sep, value = body.partition("=")
    return dict(type="Label", fields=dict(assigned=bool(sep), key=trim(key), value=trim(value)))


def cases():
    texts = ["", " ", "\0", "é", "e\u0301", "🎸", "🎸a🎸", "a🎸!", "xyxy", "\U0010ffff",
             "a\0b", "  \t\r\n\u0085\u00a0", "\u3000 a\u2028b\u2009", "\x1c\x1f",
             "\u200b x \ufeff", "tag:", "tag:=", "  tag: 🎸 = e\u0301=é;\t", "=;", "tag:tag:x==;;"]
    rng = Random(8301)
    for _ in range(64):
        texts.append("".join(rng.choices("aAb🎸ée\u0301\u200b\u2003\x1d\0\n;= ", k=rng.randrange(50))))
    for text in texts:
        yield "Caller.Clean", [text], trim(text), None
        for sep in ("=", "🎸", "\0", "\u0301", " ", "\U0010ffff"):
            yield "Caller.Parts", [text, sep], parts(text, sep), None
        for part in ("", text, text[:2], text[-2:], "🎸", "é", "e\u0301", "A", "xy", "ab", "\0"):
            yield "Caller.Starts", [text, part], text.startswith(part), None
            yield "Caller.Ends", [text, part], text.endswith(part), None
            yield "Caller.WithoutFirst", [text, part], text.removeprefix(part), None
            yield "Caller.WithoutLast", [text, part], text.removesuffix(part), None
        yield "Labels.Parse", [text, str(len(text))], label(text), None
        yield "Labels.Parse", [text, str(len(text)-1)], None, "Contract"


def demand(limit):
    large = "🎸!" + "🐍" * 32768
    if limit == 0:
        yield "Caller.Head", [large, "!", False], large, None
        yield "Caller.Clean", [""], "", None
        yield "Caller.Parts", ["", "!"], parts("", "!"), None
        yield "Caller.Starts", [large, "🎸"], True, None
        yield "Labels.Parse", [large, "2"], None, "Contract"
    elif limit == 1:
        yield "Caller.Head", [large, "!", True], None, "IterationLimit"
        yield "Caller.Parts", [large, "🎸"], parts(large, "🎸"), None
        yield "Caller.Clean", ["🎸 "], None, "IterationLimit"
    elif limit == 2:
        yield "Caller.Head", [large, "!", True], "🎸", None
        yield "Caller.Parts", [large, "!"], parts(large, "!"), None
        yield "Caller.Clean", ["🎸 "], "🎸", None
        yield "Caller.Parts", ["🎸!🐍", "="], None, "IterationLimit"


def serve(plan, rows, *options):
    requests, pending = [], {}
    for index, (entry, args, value, failure) in enumerate(rows):
        key = str(index)
        requests.append(json.dumps(dict(id=key, entry=entry, args=args)))
        pending[key] = dict(id=key, value=value, failure=failure, calls=[], publication=None)
    replies = run(HOST, "--serve", plan, *options, payload=("\n".join(requests)+"\n").encode())
    for line in replies.splitlines():
        row = json.loads(line)
        expected = pending.pop(row["id"])
        if expected["failure"] == "IterationLimit":
            row.pop("detail", None)
        if row != expected:
            raise AssertionError((requests[int(row["id"])][:180], str(expected)[:200], str(row)[:200]))
    if pending:
        raise AssertionError(("missing replies", len(pending)))
    return len(requests)


def pack(path, *arguments):
    data = run(LIB, "pack", *arguments)
    path.write_bytes(data)
    return ["--module", path, sha256(data).hexdigest()]


def check(folder):
    # Supply v3 manifests without modifying the original character sources.
    units = []
    for source in SOURCES[:2]:
        unit = folder / source.name
        unit.write_bytes(source.read_bytes())
        Path(str(unit)+".json").write_text(json.dumps(dict(schema="give.project.v3", source=unit.name)))
        units.append(unit)
    chars = pack(folder / "chars.module", "Give.Characters", *units)
    text = pack(folder / "text.module", *chars, "Give.Text", *SOURCES[2:])
    metadata = json.loads(text[1].read_bytes())
    if metadata["dependencies"] != [dict(name="Give.Characters", sha256=chars[2])]:
        raise AssertionError("Give.Text must record the exact Give.Characters digest")
    source = run(LIB, "package", *ROOTS, *SOURCES, *CLIENTS)
    pinned = run(LIB, "package", *text, *chars, *ROOTS, *CLIENTS)
    reversed_order = run(LIB, "package", *chars, *text, *ROOTS, *CLIENTS)
    if source != pinned or pinned != reversed_order:
        raise AssertionError("Source or module order changed the package")

    linked = folder / "key.json"
    linked.write_bytes(run(LIB, "link", *chars, *text[1:], HERE / "checks/Key.gv"))
    for mode in ([], ["--checked"]):
        serve(linked, [("Key.main", [line], trim(line.partition("=")[0]), None)
                       for line in ("", "=empty", " no separator ", "\u2002🎸 =x=y", "e\u0301=")],
              "--scalar", "Key.main", *mode)

    # The original failing import is a separate, minimal library.
    minimal = HERE / "import-repro/Import.gv"
    before = pack(folder / "before.module", *chars, "Give.Text", minimal)
    client = folder / "Client.gv"
    client.write_text("""namespace Client;
import Give.Text;
public string Key(string input) { return Before(input, '='); }
""")
    probe = folder / "client.json"
    probe.write_bytes(run(LIB, "package", *before, *chars, "--entry", "Client.Key", client))
    serve(probe, [("Client.Key", ["🎸=value"], "🎸", None)], "--checked")

    # No implicit transitives, and no replacement with another correctly
    # pinned module that has the same name and signatures.
    run(LIB, "package", *text, *ROOTS, *CLIENTS, rejected=b"Missing pinned module 'Give.Characters'")
    run(LIB, "package", *text, *chars[:2], "0"*64, *ROOTS, *CLIENTS,
        rejected=b"incorrect SHA-256 pin")
    client.write_text("""namespace Client;
import Give.Text;
public int Leaked(string input) { return IndexOf(input, '='); }
""")
    run(LIB, "package", *text, *chars, "--entry", "Client.Leaked", client, rejected=b"IndexOf")
    units[1].write_text(units[1].read_text().replace("return -1;", "return -2;"))
    replacement = pack(folder / "other.module", "Give.Characters", *units)
    if replacement[2] == chars[2]:
        raise AssertionError("Changed source retained the old digest")
    run(LIB, "package", *text, *replacement, *ROOTS, *CLIENTS,
        rejected=b"Stale pin for module 'Give.Characters'")
    print("PASS independent import, both orders, no re-export, missing and mismatched dependencies")
    activities = [step["activity"]["name"] for body in json.loads(source)["bodies"]
                  for export in body["exports"] for step in export["plan"]["steps"]]
    if "CodePointRange" not in activities or "CodePointAt" in activities:
        raise AssertionError("Expected forward scalar traversals and range extraction")
    count = 0
    for name, data in (("source", source), ("pinned", pinned)):
        plan = folder / (name + ".json")
        plan.write_bytes(data)
        for mode in (["--checked"], ["--workers", "2"]):
            total = serve(plan, cases(), *mode)
            for limit in range(3):
                total += serve(plan, demand(limit), *mode, "--iteration-limit", str(limit))
            print("PASS", name, *mode, total, flush=True)
            count += total
    print("PASS", count, "scalar text replies, identical packages")
    print("Give.Characters", chars[2], "Give.Text", text[2])


if __name__ == "__main__":
    with TemporaryDirectory() as tmp:
        check(Path(tmp))
