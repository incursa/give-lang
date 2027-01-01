# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build a real checked table, independently reconstruct its approval and probe both runners."""
import hashlib
import json
from pathlib import Path
import struct
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[2]
LIB = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
SAMPLE = ROOT / "examples/tables/Lookup.gv"
LOOKUP = "79cdb6a2463cab83fea57fa66b3c9a943abe9a39bd584eafe0ec161f88567c07"
MIB = 1 << 20


def require(test, detail):
    if not test:
        raise AssertionError(detail)


def command(*args, stdin=b"", error=None, launcher=False):
    exe = [ROOT / "give"] if launcher else ["dotnet", LIB]
    p = subprocess.run([*exe, *args], cwd=ROOT, capture_output=True, input=stdin)
    if error is None:
        require(p.returncode == 0 and not p.stderr, (args, p.returncode, p.stderr[:500]))
    else:
        require(p.returncode == 1 and not p.stdout and error.encode() in p.stderr, (args, p.returncode, p.stdout[:100], p.stderr[:500]))
    return p.stdout


def digest(content):
    return hashlib.sha256(content).digest()


def field(b):
    return struct.pack("<I", len(b)) + b


def independent(out, payload, count=1):
    program = (out / "reader.json").read_bytes()
    require(set(p.name for p in out.iterdir()) == {"table.gtb", "reader.json", "table.sha256"}, "deployment files")
    require(b"Page" not in program and len(program) < 8192, "builder leaked")
    sha = digest(payload)
    ty = digest(b"give.frozen.type.v1\0raw-bytes.v1\0bytes")
    record = ty + sha + struct.pack("<qq", 0, len(payload))
    handle = digest(b"FrozenResources/reference/1\0" + record)
    directory = (struct.pack("<8sii", b"GIVETB01", 1, count) + sha + struct.pack("<q", len(payload))
                 + (handle + record) * count)
    pin = digest(directory)
    require((out / "table.sha256").read_bytes() == pin.hex().encode(), "table pin")
    with (out / "table.gtb").open("rb") as frame:
        require(frame.read(len(directory)) == directory and frame.read() == payload, "table bytes")
    return digest(field(b"give.frozen.reader.v1") + field(program) + field(pin)
                  + struct.pack("<I", count) + (field(handle) + field(ty)) * count).hex()


def verify(out, pin, cases, options=(), launcher=False):
    frames = "".join(json.dumps(row) + "\n" for row, _ in cases).encode()
    expected = [{"ok": True, "value": str(v)} if isinstance(v, int) else
                {"ok": False, "error": v} for _, v in cases]
    for checked in ([], ["--checked"]):
        actual = command("frozen", out, pin, *options, *checked, stdin=frames, launcher=launcher)
        require([json.loads(x) for x in actual.splitlines()] == expected, (checked, actual[:256], expected[:10]))


def test(tmp, large):
    out = tmp / "deployment with spaces"
    require(command("check", SAMPLE, launcher=True) == b"PASS Give types\n", "standalone explicit check")
    pin = command("freeze", SAMPLE, out, launcher=True).decode().strip()
    expected = b"".join(bytes([page]) * 65536 for page in range(64))
    require(pin == LOOKUP == independent(out, expected), "first 4 MiB")
    cases = [([str(j)], i) for i in range(64) for j in (i << 16, ((i + 1) << 16) - 1)]
    cases += [([str(i)], "Bounds") for i in (-2147483648, -1, len(expected), 2147483647)]
    cases += [(row, "InvalidRequest") for row in ([], {}, [True], [1], ["2147483648"], ["1", "2"])]
    verify(out, pin, cases, launcher=True)
    subprocess.run(["node", ROOT / "Experiments/PipelineJS/frozen-reader-check.cjs", out], check=True)
    command("freeze", SAMPLE, out, error="new directory")
    require(independent(out, expected) == pin, "previous publication overwritten")

    source = tmp / "Changed.gv"
    original = SAMPLE.read_text()
    source.write_text(original.replace("Byte(page)", "Byte(page+1)"))
    other = tmp / "changed"
    changed = command("freeze", source, other).decode().strip()
    require(pin != changed and (out / "reader.json").read_bytes() == (other / "reader.json").read_bytes(), "builder identity")
    verify(other, changed, [(["0"], 1), (["65536"], 2)])
    for a, b in ((out, changed), (other, pin), (out, "0" * 64)):
        command("frozen", a, b, stdin=b'["1"]\n', error="Unapproved")
    plan = out / "reader.json"
    saved = plan.read_bytes()
    plan.write_bytes(saved + b"\n")
    command("frozen", out, pin, error="canonical")
    plan.write_bytes(saved)
    file = out / "table.gtb"
    with file.open("r+b") as stream:
        stream.seek(-1, 2)
        stream.write(b"\0")
    command("frozen", out, pin, error="digest")
    with file.open("r+b") as stream:
        stream.seek(-1, 2)
        stream.write(expected[-1:])
        stream.write(b"\0")
    command("frozen", out, pin, error="Wrong frozen payload length")

    bad = tmp / "rejected"
    for opt, error in (("--const-output", "--const-output"), ("--const-bytes", "--const-bytes"),
                       ("--const-slots", "--const-slots"), ("--const-iterations", "--const-iterations")):
        command("freeze", opt, "0", source, bad, error=error)
        require(not bad.exists(), "published quota refusal")
    source.write_text(original.replace("Byte(page)", "Byte(1/(2-page))"))
    command("freeze", source, bad, error="page 2")
    require(not bad.exists() and not list(tmp.glob(".give-frozen-*")), "staging left behind")

    source.write_text("""namespace Values;
private const FrozenBytes Codes=FreezePages(4, Page);
private const FrozenBytes Alias=FreezePages(4, Page);
private bytes Page(int n){return Byte(n);}
public int main(int stop){
  var total=0;
  foreach(var x in Codes) {
    if(x==stop){break;}
    if(x==1){continue;}
    total=total+Alias[x];
  }
  return total;
}
""")
    project = Path(str(source) + ".json")
    project.write_text(json.dumps({"schema": "give.project.v3", "source": source.name}))
    require(command("project-check", source) == b"PASS Give types\n", "manifest check")
    command("project-plan", source, error="give freeze")
    scan = tmp / "scan"
    scanpin = command("freeze", "--const-iterations", "4", "--const-output", "12", source, scan).decode().strip()
    require(independent(scan, bytes(range(4)), 2) == scanpin, "aliased table and loop")
    verify(scan, scanpin, [(["0"], 0), (["1"], 0), (["3"], 2), (["-1"], 5)])
    verify(scan, scanpin, [(["0"], 0), (["1"], "IterationLimit"), (["0"], 0)], ("--iteration-limit", "1"))
    command("frozen", scan, scanpin, "--iteration-limit", "-1", error="nonnegative")
    project.write_text(json.dumps({"schema": "give.project.v3", "source": "Wrong.gv"}))
    command("freeze", source, bad, error="different source")
    project.unlink()
    print(f"PASS 4 MiB checked build, exact reader and frame, {len(cases)} rows per mode, isolation, faults and loop quotas")
    if large:
        source.write_text(original.replace("(64,", "(256,"))
        full = tmp / "full"
        options = ["--const-bytes", str(128 * MIB), "--const-output"]
        command("freeze", *options, str(16 * MIB + 3), source, bad, error="--const-output")
        fullpin = command("freeze", *options, str(16 * MIB + 4), source, full).decode().strip()
        require(fullpin == independent(full, b"".join(bytes([page]) * 65536 for page in range(256))), "16 MiB identity")
        edges = [([str(n)], n >> 16) for n in (0, 1, 65535, MIB, 8*MIB, 16*MIB-1)]
        verify(full, fullpin, edges + [([str(16*MIB)], "Bounds")])
        print("PASS 16 MiB producer with exact and one-short output quotas, independent pin and both reader modes")


if __name__ == "__main__":
    require(sys.argv[1:] in ([], ["--large"]), "usage: build.py [--large]")
    with tempfile.TemporaryDirectory(prefix="give-frozen-") as temp:
        test(Path(temp), bool(sys.argv[1:]))
