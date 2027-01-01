# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise typed and byte-table deployments through the public CLI, offline."""
from hashlib import sha256
import json
import os
import select
import signal
from pathlib import Path
import struct
import subprocess
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[2]
DLL = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
ARRAY = """namespace Demo;
private const FrozenArray Squares = FreezeArray(10, Square);
private int Square(int i) { return i * i; }
public int main(int n) { return Squares[n]; }
"""
ASSOCIATIVE = """namespace Demo;
private const FrozenSet S = FreezeSet(5, Key);
private const FrozenMap M = FreezeMap(5, Key, Value);
private int Key(int i) { return 2 * i + 1; }
private int Value(int i) { return 100 + i; }
public int main(int n) {
    if (n == -1) { return Count(S); }
    if (n == -2) { return M[0]; }
    if (Contains(S, n) && Contains(M, n)) { return M[n]; }
    return -1;
}
"""
LOOP = ARRAY.replace("return Squares[n];", """
    var total = 0;
    for (var i = 0; i < n; i++) { total = total + Squares[i]; }
    return total;""")
PRICES = """namespace Shop;
private record Rate { int value; string currency; requires Valid; }
private bool Valid(int value, string currency) { return value > 0; }
private const FrozenArray Prices = FreezeArray(10, Item);
private Rate Item(int i) { return Rate(10 + i, "USD"); }
public int main(int n) { return Prices[n].value; }
"""
BYTES = """namespace Legacy;
private const FrozenBytes Codes = FreezePages(3, Page);
private bytes Page(int n) { return Byte(7 + n); }
public int main(int i) { return Codes[i]; }
"""
REQUEST = b'["1"]\n'


def require(ok, detail):
    if not ok:
        raise AssertionError(detail)


def command(*args, data=b"", reject=False, launch=False):
    exe = [ROOT / "give"] if launch else ["dotnet", DLL]
    p = subprocess.run([*exe, *args], input=data, capture_output=True, cwd=ROOT, timeout=120)
    if reject:
        require(p.returncode == 1 and not p.stdout and p.stderr and b"Unhandled exception" not in p.stderr,
                (args, p.returncode, p.stdout[:100], p.stderr[:300]))
    else:
        require(p.returncode == 0 and not p.stderr, (args, p.returncode, p.stderr[:300]))
    return p.stderr if reject else p.stdout


def freeze(folder, name, text, launch=False):
    source, out = folder / f"{name}.gv", folder / name
    source.write_text(text)
    stdout = command("freeze", source, out, launch=launch)
    raw = (out / "query.json").read_bytes()
    pin = sha256(raw).hexdigest()
    require(stdout.decode().splitlines() == [pin], "Expected only the canonical query approval")
    require({p.name for p in out.iterdir()} == {"table.gtb", "table.sha256", "query.json"}, name)
    obj = json.loads(raw)
    frame = (out / "table.gtb").read_bytes()
    magic, blobs, slots = struct.unpack_from("<8sii", frame)
    directory = frame[:16 + 40 * blobs + 112 * slots]
    require(magic == b"GIVETB01" and obj["schema"] == "give.collections.v1", name)
    require(sha256(directory).hexdigest() == obj["table"] == (out / "table.sha256").read_text() != pin,
            "Table and query approvals")
    require(len(obj["slots"]) == slots, name)
    for i, slot in enumerate(obj["slots"]):
        offset = 16 + 40 * blobs + 112 * i
        require(bytes.fromhex(slot["id"] + slot["typeId"]) == directory[offset:offset + 64], (name, i))
    return out, pin


def rows(out, pin, cases, *options, launch=False):
    data = b"\n".join(json.dumps(args).encode() for args, value in cases)
    expected = [dict(ok=True, value=str(v)) if isinstance(v, int) else dict(ok=False, error=v) for _, v in cases]
    for mode in ([], ["--checked"]):
        raw = command("frozen", out, pin, *mode, *options, data=data, launch=launch)
        require([json.loads(line) for line in raw.splitlines()] == expected, (mode, raw[:500], expected))


def rejected(out, pin, *options):
    return command("frozen", out, pin, *options, data=REQUEST, reject=True)


def cancel_waiting(out, pin):
    if os.name != "posix" or signal.getsignal(signal.SIGINT) == signal.SIG_IGN:
        return
    with subprocess.Popen(["dotnet", DLL, "frozen", out, pin], stdin=subprocess.PIPE,
                          stdout=subprocess.PIPE, stderr=subprocess.PIPE, cwd=ROOT) as child:
        try:
            child.stdin.write(REQUEST)
            child.stdin.flush()
            require(select.select([child.stdout], [], [], 15)[0], "No first response")
            require(json.loads(child.stdout.readline()) == dict(ok=True, value="1"), "First request")
            child.send_signal(signal.SIGINT)
            require(child.wait(timeout=15) == 130 and not child.stdout.read(), "Cancellation")
        finally:
            if child.poll() is None:
                child.kill()


def corrupt_count(out, frame, original):
    # Recompute the entire outer chain so only the array's inner count is wrong.
    header = frame[:16]
    require(struct.unpack_from("<ii", header, 8) == (1, 1), "Expected one array window")
    body = frame[168:]
    require(body[:8] == b"GIVECOL1", body[:8])
    body = body[:40] + struct.pack("<i", 11) + body[44:]
    blob = sha256(body).digest()
    binding = frame[88:120] + blob + struct.pack("<qq", 0, len(body))
    ref = sha256(b"FrozenResources/reference/1\0" + binding).digest()
    directory = header + blob + struct.pack("<q", len(body)) + ref + binding
    digest = sha256(directory).hexdigest().encode()
    query = original.replace(sha256(frame[:168]).hexdigest().encode(), digest)
    query = query.replace(frame[56:88].hex().encode(), ref.hex().encode())
    (out / "table.gtb").write_bytes(directory + body)
    (out / "table.sha256").write_bytes(digest)
    (out / "query.json").write_bytes(query)
    error = rejected(out, sha256(query).hexdigest())
    require(b"Impossible collection count" in error, error)


def damage(out, pin):
    query, payload, digest = (out / n for n in ("query.json", "table.gtb", "table.sha256"))
    original = query.read_bytes()
    # Give even a malformed query its own correct hash. Approval alone
    # cannot admit a changed version, arbitrary callback or noncanonical bytes.
    for bad in (original + b"\n", original[:-1], original.replace(b"give.collections.v1", b"give.collections.v0"),
                original.replace(b"host.Tables.", b"host.Other."), original.replace(b'"Array"', b'"Set"'),
                original.replace(b'{"schema":', b'{"schema":null,"schema":', 1)):
        require(bad != original, "Missed query mutation")
        query.write_bytes(bad)
        rejected(out, sha256(bad).hexdigest())
    query.write_bytes(original)
    frame = payload.read_bytes()
    identity = digest.read_bytes()
    corrupt_count(out, frame, original)
    digest.write_bytes(identity)
    query.write_bytes(original)
    for bad in (b"GIVETB00" + frame[8:], frame[:12], frame[:-1], frame + b"\0",
                frame[:-1] + bytes([frame[-1] ^ 1])):
        payload.write_bytes(bad)
        rejected(out, pin)
    payload.write_bytes(frame)
    for bad in (identity + b"\n", identity[:-1], b"0" * 64):
        digest.write_bytes(bad)
        rejected(out, pin)
    digest.write_bytes(identity)
    for file, size in ((query, 48 << 20), (payload, 40 << 20)):
        saved = file.read_bytes()
        with file.open("wb") as f:
            f.truncate(size + 1)
        rejected(out, pin)
        file.write_bytes(saved)
    # The target bytes are unchanged. Only the form of the file differs.
    for file in (query, payload, digest, out):
        moved = file.with_name(file.name + "-target")
        file.rename(moved)
        try:
            file.symlink_to(moved, target_is_directory=moved.is_dir())
        except (OSError, NotImplementedError):
            moved.rename(file)
            print("SKIP links unavailable")
            break
        try:
            rejected(out, pin)
            if file == out:
                rejected(str(out) + os.sep, pin)
        finally:
            file.unlink()
            moved.rename(file)
    rows(out, pin, [(["9"], 81)])


def record_result(folder):
    source = """namespace Returns;
public record Coin { int amount; string unit; }
public record Price { Coin usd; bool onSale; }
private const FrozenMap Prices = FreezeMap(4, Rank, Item);
private int Rank(int i) { return i * 10; }
private Price Item(int i) { return Price(Coin(i + 2, "USD"), i < 1); }
public Price main(int n) { return Prices[n]; }
"""
    out, pin = freeze(folder, "Published", source)
    for mode in ([], ["--checked"]):
        actual = command("frozen", out, pin, *mode, "--iteration-limit", "0", data=b'["0"]\n["30"]\n["40"]\n')
        expected = [
            dict(ok=True, value=dict(type="Price", fields=dict(
                usd=dict(type="Coin", fields=dict(amount=str(i + 2), unit="USD")), onSale=i == 0)))
            for i in (0, 3)]
        expected.append(dict(ok=False, error="Bounds"))
        require([json.loads(line) for line in actual.splitlines()] == expected, (mode, actual))


def test(folder):
    record_result(folder)
    out, pin = freeze(folder, "array with spaces", ARRAY, launch=True)
    # The count and ten int results are charged to the same build meter.
    checked = command("check", "--const-output", "44", folder / "array with spaces.gv", launch=True)
    require(checked.splitlines() == [b"PASS Give types"], checked)
    query = json.loads((out / "query.json").read_bytes())
    require([s["kind"] for s in query["slots"]] == ["Array"], query["slots"])
    require((out / "table.gtb").read_bytes().endswith(struct.pack("<11i", 10, *(i*i for i in range(10)))),
            "Wrong array values")
    rows(out, pin, [([str(i)], i*i) for i in range(10)] +
         [(["-1"], "Bounds"), (["10"], "Bounds"), (["2147483647"], "Bounds")] +
         [(row, "InvalidRequest") for row in ([], {}, [None], [True], [1], ["1", "2"], ["2147483648"])] +
         [(["3"], 9)], launch=True)
    for flags in (["--checked", "--checked"], ["--iteration-limit", "-1"], ["--iteration-limit"],
                  ["--iteration-limit", "0", "--iteration-limit", "1"]):
        rejected(out, pin, *flags)
    for data in (b"x" * 65537 + b"\n", b"\xff\n"):
        command("frozen", out, pin, data=data, reject=True)
    raw = command("frozen", out, pin, data=b'{\n["2"]\n')
    require([json.loads(line) for line in raw.splitlines()] ==
            [dict(ok=False, error="InvalidRequest"), dict(ok=True, value="4")], raw)
    rejected(out, query["table"])
    command("freeze", folder / "array with spaces.gv", out, reject=True)
    damage(out, pin)
    cancel_waiting(out, pin)

    other, second = freeze(folder, "changed", ARRAY.replace("i * i", "i * i + 1"))
    rows(other, second, [(["2"], 5)])
    rejected(other, pin)
    rejected(out, second)
    prices, price_pin = freeze(folder, "prices", PRICES)
    rows(prices, price_pin, [(["0"], 10), (["9"], 19), (["10"], "Bounds")])
    sets, table_pin = freeze(folder, "set-map", ASSOCIATIVE)
    plan = sets / "query.json"
    obj = json.loads(plan.read_bytes())
    require([s["kind"] for s in obj["slots"]] == ["Set", "Map"], obj["slots"])
    rows(sets, table_pin, [(["-1"], 5), (["-2"], "Bounds"), (["0"], -1), (["1"], 100),
                           (["3"], 101), (["9"], 104), (["11"], -1)])
    slots = json.dumps(obj["slots"], separators=(",", ":")).encode()
    swapped = plan.read_bytes().replace(slots, json.dumps(obj["slots"][::-1], separators=(",", ":")).encode())
    plan.write_bytes(swapped)
    error = rejected(sets, sha256(swapped).hexdigest())
    require(b"Stale reference at slot 0" in error, error)

    loop, loop_pin = freeze(folder, "visits", LOOP)
    rows(loop, loop_pin, [(["3"], 5), (["4"], "IterationLimit"), (["3"], 5)], "--iteration-limit", "3")
    rows(loop, loop_pin, [(["0"], 0), (["1"], "IterationLimit")], "--iteration-limit", "0")
    source, legacy = folder / "Legacy.gv", folder / "legacy"
    source.write_text(BYTES)
    old_pin = command("freeze", source, legacy).decode().strip()
    rows(legacy, old_pin, [(["2"], 9), (["3"], "Bounds")])
    rejected(legacy, pin)
    rejected(out, old_pin)
    command("build-frozen", out, pin, folder / "numeric", reject=True)
    require(not (folder / "numeric").exists(), "Unexpected numeric output")
    (out / "reader.json").write_bytes((legacy / "reader.json").read_bytes())
    (legacy / "query.json").write_bytes((out / "query.json").read_bytes())
    rejected(legacy, old_pin)
    rejected(out, pin)

    # Producer failure after some successful rows must discard the entire stage.
    source, bad = folder / "Bad.gv", folder / "unpublished"
    for text, flags, line, reason in [
        (ARRAY.replace("i * i", "1 / (i - 3)"), [], 2, b"'Demo.Square' at index 3 failed (DivisionByZero)"),
        (ASSOCIATIVE.replace("100 + i", "100 / (i - 2)"), [], 3, b"'Demo.Value' at index 2 failed (DivisionByZero)"),
        (PRICES.replace("10 + i", "2 - i"), [], 4, b"'Shop.Item' at index 2 failed (Contract)"),
        (ASSOCIATIVE.replace("2 * i + 1", "0"), [], 2, b"Duplicate frozen key"),
        (ASSOCIATIVE, ["--const-iterations", "5"], 3, b"Constant 'M' exceeds"),
        (ARRAY, ["--const-output", "43"], 2, b"--const-output"),
    ]:
        source.write_text(text)
        issue = command("freeze", *flags, source, bad, reject=True)
        require(issue == command("project-check", *flags, source, reject=True), issue)
        require(f"Bad.gv({line},".encode() in issue and reason in issue, issue)
        require(not bad.exists() and not list(folder.glob(".give-frozen-*")), "Leaked partial output")
    print("PASS frozen typed CLI, approvals, malformed inputs, failed builds, checked and prepared, legacy bytes")


if __name__ == "__main__":
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(dir=ROOT / "tmp", prefix="frozen-cli-") as tmp:
        test(Path(tmp))
