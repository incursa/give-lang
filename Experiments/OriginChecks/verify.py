# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build an isolated BCL and check the compiled Apps debugger's source snapshots."""

import hashlib
import json
import re
import shutil
import subprocess
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
BCL = Path("Experiments/Bcl")
APPS = Path("Experiments/Apps")
TARGET = Path("bin/Release/net10.0")
APP = """type x(int);
int red(){return 1;}
int __bcl_red(){return 2;}
int __bcl_x(){return 3;}
int main(){var n=4;var m=300; /* 🌈 */ var one=Wrap(n); var two=Wrap(m);return one+two;}
int Wrap(int v){var packed=BclPackRgb(v,v,v);return packed;} // tail""".replace("\n", "\r\n")
MANIFEST = {"title": "Colors", "description": "Two calls", "inputs": [], "outputs": {}}


def check(condition, message):
    if not condition:
        raise AssertionError(message)


def unique(items):
    result = {}
    for key, value in items:
        check(key not in result, f"duplicate property {key}")
        result[key] = value
    return result


def read(path):
    # Path.read_text would normalize CRLF, invalidating both hashes and offsets.
    return path.read_bytes().decode("utf-8")


def dotnet(root, *args, commands=b""):
    run = subprocess.run(["dotnet", *args], cwd=root, input=commands, capture_output=True, timeout=90)
    check(run.returncode == 0, f"dotnet {args}: {run.stderr[-1500:]!r} {run.stdout[-1500:]!r}")
    return run.stdout


def build(root):
    for directory in (Path("."), Path("Compiler"), Path("Generated"), Path("CompilerTests"), APPS, BCL):
        dest = root / directory
        dest.mkdir(parents=True, exist_ok=True)
        for path in (ROOT / directory).iterdir():
            if path.suffix in {".cs", ".csproj", ".js", ".html", ".msf"} and path.is_file():
                shutil.copyfile(path, dest / path.name)
    sample = BCL / "sample"
    (root / sample).mkdir()
    for name in ("brightness.msf", "brightness.app.json"):
        shutil.copyfile(ROOT / sample / name, root / sample / name)

    # Change only the disposable embedded library. Shift UTF-16 edit offsets
    # and put three calls to the same helper on one line after a renamed local.
    core = root / BCL / "Core.msf"
    source = read(core)
    for name in ("green", "blue"):
        source = re.sub(r"\r?\n +var " + name + r" = BclByte", f" var {name} = BclByte", source)
    core.write_bytes(("/* 🧭 */ " + source).encode())
    dotnet(root, "build", BCL, "-c", "Release")
    return core


def units(text):
    return len(text.encode("utf-16-le")) // 2


def position(text, index):
    lines = re.split(r"\r\n?|\n", text[:index])
    return len(lines), units(lines[-1]) + 1


# Both fixtures have ASCII identifiers, decimal literals and no strings.
# Match whole comments first so names in comments cannot become rename edits.
TOKEN = re.compile(r"//[^\r\n]*|/\*.*?\*/|[A-Za-z0-9_]+|\S", re.S)


def tokens(text):
    for token in TOKEN.finditer(text):
        if not token[0].startswith(("//", "/*")):
            yield token[0], position(text, token.start()), position(text, token.end())


def compose(root, app, core, generated, renames):
    dotnet(root, BCL / TARGET / "Bcl.dll", "build", app, generated)
    text, library = read(app), read(core)
    edits = []

    def replace(token):
        name = token[0]
        if name not in renames:
            return name
        edits.append({"start": units(library[:token.start()]), "length": units(name), "replacement": renames[name]})
        return renames[name]

    expected = text + "\n\n" + TOKEN.sub(replace, library)
    check(generated.read_bytes() == expected.encode(), "unexpected composition, rename or BOM")
    metadata = json.loads(read(generated.with_suffix(".origins.json")), object_pairs_hook=unique)
    check(metadata == dict(version=1, generatedHash=hashlib.sha256(expected.encode()).hexdigest().upper(),
                           appPath=str(app), appSource=text, librarySource=library, edits=edits),
          "incorrect source snapshots, hash or UTF-16 edit list")
    return metadata


def frame(path, start, end):
    return dict(path=str(path), line=start[0], column=start[1], endLine=end[0], endColumn=end[1])


def stacks(sites, generated, sources):
    # Align the token streams independently of the sidecar. A rename preserves
    # token order, even when the start AND end columns of a span have changed.
    compiled = list(tokens(read(generated)))
    original = [(path, start, end) for path in sources for _, start, end in tokens(read(path))]
    check(len(compiled) == len(original), "the two snapshots have different token counts")
    starts, ends, calls = {}, {}, {}
    caller = None
    for i, (name, start, end) in enumerate(compiled):
        path, left, right = original[i]
        starts[start] = path, left
        ends[end] = path, right
        if i + 1 < len(compiled) and compiled[i + 1][0] == "(":
            # All reachable fixture functions return int. Their invocations
            # either initialize a named binding or occur directly in a return.
            previous = compiled[i - 1][0] if i else None
            if previous == "int":
                caller = name
            elif previous in ("=", "return"):
                binding = compiled[i - 2][0] if previous == "=" else None
                calls[caller, name, binding] = start[0], frame(path, left, right)

    result = {}
    for node, site in sites.items():
        names = site["calls"]
        check(names[0] == "main" and names[-1] == site["function"] and len(names) == len(site["callLines"]) + 1,
              f"broken call chain for {node}")
        chain = []
        for caller, callee, line in zip(names, names[1:], site["callLines"]):
            # The assignment in the ID identifies the invocation independently
            # of the debugger's line and column. A bare return has no assignment.
            matches = [calls[caller, callee, part] for part in node.split("/") if (caller, callee, part) in calls]
            if not matches:
                matches = [calls[caller, callee, None]]
            check(len(matches) == 1 and matches[0][0] == line, f"wrong {caller} to {callee} call in {node}")
            chain.append(matches[0][1])
        path, start = starts[site["line"], site["column"]]
        end_path, end = ends[site["endLine"], site["endColumn"]]
        check(path == end_path and start < end, f"bad leaf in {node}")
        result[node] = chain + [frame(path, start, end)]
    return result


def debug(root, generated, value):
    # The fixtures have no delayed providers. A finite batch of acknowledgments
    # runs each compiled debug session all the way through publication and drain.
    data = dotnet(root, APPS / TARGET / "Apps.dll", "debug", generated, commands=b"next\n" * 2048)
    program, *events = [json.loads(line, object_pairs_hook=unique) for line in data.splitlines()]
    check(program["kind"] == "program" and program["path"] == str(generated) and
          program["source"] == read(generated), "wrong generated snapshot")
    nodes = {n["id"] for n in program["graph"]["nodes"]}
    check(nodes == program["sites"].keys() == program["origins"].keys(), "missing or extra occurrence")
    check([e["value"] for e in events if e["kind"] == "publish"] == [value] and events[-1]["kind"] == "drain",
          f"debugged program did not publish {value} and drain")
    return program


def check_case(root, app, core, value, renames):
    generated = root / "composed" / app.name
    sidecar = generated.with_suffix(".origins.json")
    metadata = compose(root, app, core, generated, renames)
    valid = debug(root, generated, value)
    generated_frames = stacks(valid["sites"], generated, [generated])
    original_frames = stacks(valid["sites"], generated, [app, core])

    def verify(header, label, mapped):
        paths = [generated, app, core] if mapped else [generated]
        check(header["documents"] == {str(p): read(p) for p in paths}, f"{label}: wrong document set or text")
        check(header["graph"] == valid["graph"] and header["sites"] == valid["sites"],
              f"{label}: changed graph or generated sites")
        expected = original_frames if mapped else generated_frames
        for node, frames in expected.items():
            actual = header["origins"][node]
            if actual != frames:
                raise AssertionError(f"{label} {node}: expected {frames}, got {actual}")

    verify(valid, app.name, True)
    print(f"PASS {app.name}: {len(valid['sites'])} nodes, {len(metadata['edits'])} renames")
    if not renames:
        return

    # Two outer calls, each with three same-line channel calls. Verify the
    # exact leaf text too, independently of the generated site coordinates.
    leaf = "x < 256"
    library = read(core)
    at = library.index(leaf, library.index("int BclByteUpper("))
    expected = frame(core, position(library, at), position(library, at + len(leaf)))
    columns = set()
    for node in valid["graph"]["nodes"]:
        if node["function"] == "BclByteUpper" and node["op"] == "less":
            chain = valid["origins"][node["id"]]
            check(len(chain) == 5 and chain[-1] == expected, "incorrect nested comparison")
            columns.add((chain[0]["column"], chain[2]["column"]))
    check(len(columns) == 6, "same-line callers collapsed")
    product = "red * 65536"
    at = library.index(product, library.index("int BclPackRgb("))
    expected = frame(core, position(library, at), position(library, at + len(product)))
    check(sum(stack[-1] == expected for stack in original_frames.values()) == 2,
          "renamed arithmetic leaf was not restored twice")

    def fallback(path, replacement, label):
        saved = path.read_bytes()
        try:
            if replacement is None:
                path.unlink()
            else:
                path.write_bytes(replacement)
            verify(debug(root, generated, value), label, False)
        finally:
            path.write_bytes(saved)

    for path in (app, core):
        fallback(path, path.read_bytes() + b"\n// changed", f"edited {path.name}")
        fallback(path, None, f"missing {path.name}")
    fallback(generated, generated.read_bytes() + b"\n// changed", "stale composed hash")
    fallback(sidecar, None, "missing metadata")
    fallback(sidecar, b'{"version":', "truncated JSON")
    fallback(sidecar, b'{"version":1,' + sidecar.read_bytes()[1:], "duplicate property")
    fallback(sidecar, b"\xff\x00", "invalid UTF-8")
    edits = metadata["edits"]
    for label, changes in [
        ("unsupported version", {"version": 2}),
        ("relative app path", {"appPath": app.name}),
        ("incorrect hash", {"generatedHash": "0" * 64}),
        ("different app", {"appSource": "int main(){return 1;}"}),
        ("different library", {"librarySource": ""}),
        ("omitted renames", {"edits": []}),
        ("different replacement", {"edits": [dict(edits[0], replacement="other"), *edits[1:]]}),
        ("reversed edits", {"edits": edits[::-1]}),
        ("overlapping edits", {"edits": [edits[0], *edits]}),
        ("invalid offset", {"edits": [dict(edits[0], start=2147483647)]}),
        ("null edit", {"edits": [None]}),
    ]:
        fallback(sidecar, json.dumps({**metadata, **changes}).encode(), label)
    verify(debug(root, generated, value), "restored originals", True)
    print("PASS all-generated fallback and recovery after restoring originals")

    # Recompose the same destination after a valid application edit. Every
    # generated site moves down one line, but the original Core sites do not.
    app.write_bytes(b"// revised\r\n" + app.read_bytes())
    updated = compose(root, app, core, generated, renames)
    rebuilt = debug(root, generated, value)
    check(updated["generatedHash"] != metadata["generatedHash"] and rebuilt["graph"] == valid["graph"],
          "recomposition did not preserve the graph under a trivia edit")
    check(rebuilt["documents"] == {str(p): read(p) for p in (generated, app, core)},
          "stale document after recomposition")
    for node, frames in original_frames.items():
        shifted = [dict(f, line=f["line"] + 1, endLine=f["endLine"] + 1) if f["path"] == str(app) else f
                   for f in frames]
        site = valid["sites"][node]
        moved = dict(site, line=site["line"] + 1, endLine=site["endLine"] + 1,
                     callLines=[line + 1 for line in site["callLines"]])
        check(rebuilt["origins"][node] == shifted and rebuilt["sites"][node] == moved,
              f"stale frame after recomposition at {node}")
    print("PASS recomposition after CRLF edit")


def main():
    scratch = ROOT / "tmp"
    scratch.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=scratch, prefix="origin-checks-") as directory:
        root = Path(directory)
        core = build(root)
        check_case(root, root / BCL / "sample/brightness.msf", core, 4947633, {})
        app = root / "two calls.msf"
        app.write_bytes(APP.encode())
        app.with_suffix(".app.json").write_text(json.dumps(MANIFEST), encoding="utf-8")
        check_case(root, app, core, 0x040404 + 0xffffff, {"x": "__bcl_x_", "red": "__bcl_red_"})


if __name__ == "__main__":
    main()
