# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Keep CLI-generated artifacts and independently validate the ordinal rewrite."""
from base64 import b64encode
from hashlib import sha256
import json
from pathlib import Path
from struct import pack_into
import subprocess
import sys
from tempfile import TemporaryDirectory

from check import check, columns, DICTIONARY, DLL, HERE, ROOT, run, verify

PROOFS = ROOT / "examples/collections/Ordinals.gv"


def verify_pair(out, name, before, after, status=0):
    target = out / name
    with TemporaryDirectory() as temp:
        left, right = Path(temp) / "left", Path(temp) / "right"
        left.write_bytes(before)
        right.write_bytes(after)
        run("dotnet", DLL, "--pair", left, right, "--out", target, status=status)
    pair = target / "pair"
    report = verify(pair)
    expected = {0: "Proved", 2: "Counterexample", 3: "Unknown"}[status]
    check(report["Verdict"] == expected and "contradicted" not in report["Reason"], report)
    check((pair / "before.json").read_bytes() == before and (pair / "after.json").read_bytes() == after,
          "altered evidence")
    if status == 0:
        reads = report["IdentityReads"]
        check(len(reads) == 1 and (reads[0]["Count"], reads[0]["Low"], reads[0]["High"]) == (32, 0, 31),
              "expected complete guarded ordinal evidence")
    print(name, expected, len(before), len(after), report["AfterSha256"])
    return report


def replace_column(wire, original, row, value):
    def payload(data):
        return b64encode(data).replace(b"+", b"\\u002B")

    changed = bytearray(original)
    # Fixture edit only. The checker uses the typed model codec, never these offsets.
    pack_into("<i", changed, 44 + 4 * row, value)
    check(wire.count(payload(original)) == 1 and changed != original, "ineffective fixture edit")
    return wire.replace(payload(original), payload(changed))


def controls(out, original, candidate):
    values, offsets = columns(original)
    check([len(values), len(offsets)] == [172, 216] and columns(candidate) == [offsets],
          "expected 388 -> 216 column bytes retaining only the original offsets")
    report = verify_pair(out, "digit", original, candidate)
    check(report["DifferentialPairs"] == 45 and report["InconclusivePairs"] == 0, report)
    check({(p["Before"], p["After"]) for p in report["SampledLogicalBytes"]} ==
          {(0, 0), (432, 432), (776, 432)}, "unexpected checked sample charges")

    verify_pair(out, "changed-value", replace_column(original, values, 0, 71), candidate, 2)
    verify_pair(out, "unsampled-value", replace_column(original, values, 2, 71), candidate, 3)
    verify_pair(out, "changed-offset", original, replace_column(candidate, offsets, 0, 2), 2)
    # 'O' is an alias. Altering the unreachable cell must still break graph identity.
    dormant = ord("O") - ord("0")
    verify_pair(out, "dormant-offset", original, replace_column(candidate, offsets, dormant, 3), 3)
    # The conservative envelope now includes 32 even though 'O' is handled earlier.
    verify_pair(out, "unproved-bounds", replace_column(original, offsets, dormant, 33),
                replace_column(candidate, offsets, dormant, 33), 3)
    copy = b'"name":"Copy","type":"int","inputs":[4],"guards":[-6]'
    check(candidate.count(copy) == 1, "expected unique guarded copy")
    verify_pair(out, "wrong-producer", original, candidate.replace(copy, copy.replace(b"[4]", b"[3]")), 2)
    verify_pair(out, "lost-guard", original, candidate.replace(copy, copy.replace(b"[-6]", b"[]")), 3)
    for position, status in [(2, 0), (33, 2)]:
        old = replace_column(original, offsets, 0, position)
        new = replace_column(candidate, offsets, 0, position)
        r = verify_pair(out, f"redirect-{position}", old, new, status)
        if status:
            check(r["Witness"]["Before"]["Outcome"] == "Bounds", r)
    old, new = b'"literal":79', b'"literal":80'
    check(candidate.count(old) == 1, "expected unique alias predicate")
    verify_pair(out, "changed-alias", original, candidate.replace(old, new), 2)


def exercise(out):
    out.mkdir()
    run("dotnet", "build", HERE, "-c", "Release", "-m:2", "-nr:false", "-v:q")
    command = [ROOT / "give", "package", "--specialize"]
    sources = ["--entry", "Incursa.FastDigits.Digit", "--const-iterations", "635", DICTIONARY,
               "examples/fastid/dictionary/Encoding.gv", "examples/fastid/frozen/Alphabet.gv"]
    original = run(*command, *sources)
    candidate = run(*command, "--proofs", PROOFS, *sources)
    controls(out, original, candidate)
    proof = run(ROOT / "give", "proofs", PROOFS)
    (out / "proofs.json").write_bytes(proof)
    print("Proof input", len(proof), sha256(proof).hexdigest())

    # Compiler admission is a separate control. A valid file cannot certify
    # the output of an arbitrary rewrite, even if the input file was pinned.
    false = json.loads(proof)
    false["theorems"][0]["steps"][0]["references"][-1] = 0
    path = out / "invalid.proofs.json"
    path.write_text(json.dumps(false), encoding="utf-8")
    invalid = subprocess.run([*command, "--proofs", path, *sources], cwd=ROOT, capture_output=True, timeout=180)
    check(invalid.returncode > 0 and not invalid.stdout and b"MS5299" in invalid.stderr,
          ("expected rejected derivation with no published output", invalid.returncode, invalid.stderr[:512]))
    (out / "invalid.stderr").write_bytes(invalid.stderr)
    print("PASS rejected invalid derivation")


if __name__ == "__main__":
    if len(sys.argv) == 2:
        exercise(Path(sys.argv[1]).absolute())
    elif len(sys.argv) == 1:
        with TemporaryDirectory() as tmp:
            exercise(Path(tmp) / "evidence")
    else:
        sys.exit("usage: ordinals.py [NEW_DIRECTORY]")
