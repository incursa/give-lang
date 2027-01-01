# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare the retained products of the public Give package command."""
from base64 import b64decode
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
DLL = HERE / "bin/Release/net10.0/TranslationChecks.dll"
DICTIONARY = "examples/collections/FrozenDictionary.gv"


def check(ok, message):
    if not ok:
        raise AssertionError(message)


def run(*args, status=0):
    p = subprocess.run(args, cwd=ROOT, capture_output=True, timeout=180)
    check(p.returncode == status,
          (args, p.returncode, p.stderr[:512], p.stdout[-512:]))
    return p.stdout


def verify(directory):
    report = json.loads((directory / "report.json").read_bytes())
    for side in ("Before", "After"):
        data = (directory / (side.lower() + ".json")).read_bytes()
        check(sha256(data).hexdigest() == report[side + "Sha256"], (directory, side))
    check((report["Witness"] is not None) == (report["Verdict"] == "Counterexample"),
          (directory, report))
    return report


def route(directory):
    report = verify(directory)
    check(report["Verdict"] == "Proved" and report["DifferentialPairs"] == 117 and
          report["UnchangedCompletionRoots"] == ["Dispatch.Confirm", "Picking.main"], report)
    read, = report["IdentityReads"]
    check((read["Body"], read["Count"], read["Low"], read["High"], read["Operation"]) ==
          ("Dispatch.Minutes", 5, 0, 4, "Copy"), read)

    def bodies(side):
        wire = json.loads((directory / (side + ".json")).read_bytes())
        return {e["name"]: e["plan"] for b in wire["bodies"] for e in b["exports"]}

    old, new = bodies("before"), bodies("after")
    check(old.keys() == new.keys() and [k for k in old if old[k] != new[k]] == ["Dispatch.Minutes"],
          "The route optimization changed another definition")
    for table, reads in [(old, 1), (new, 0)]:
        operations = [s["activity"]["name"] for s in table["Dispatch.Minutes"]["steps"]]
        check(operations.count("ColumnCount.int") == 1 and operations.count("ColumnGet.int") == reads, operations)


def study(out):
    run("dotnet", "build", HERE, "-c", "Release", "-m:2", "-nr:false", "-v:q")
    suite = out / "cases"
    print(run("dotnet", DLL, "--out", suite).decode().strip())
    # Reopen artifacts produced by the built-in suite. A mismatched result
    # and insufficient proof each have a distinct process status.
    for name, status in [("missed-loop-caller", 2), ("missed-transitive-caller", 2),
                         ("capture-swap", 2), ("rare-input", 3), ("changed-grant", 3),
                         ("route-time", 0), ("route-rare-validator", 3)]:
        pair = suite / name
        run("dotnet", DLL, "--pair", pair / "before.json", pair / "after.json", status=status)
    run("dotnet", DLL, "--out", suite, status=1)
    for path in suite.glob("*/report.json"):
        verify(path.parent)
    route(suite / "route-time")
    bad = out / "bad.json"
    before = suite / "direct/before.json"
    for data in (b"{", before.read_bytes() + b" ", b" " * ((1 << 20) + 1)):
        bad.write_bytes(data)
        run("dotnet", DLL, "--pair", before, bad, "--out", out / "invalid", status=1)
        check(not (out / "invalid").exists(), "Invalid input published evidence")
    bad.unlink()


def proved_pair(out, name, old, new):
    target = out / name
    with TemporaryDirectory() as temp:
        left, right = (Path(temp) / key for key in ("left", "right"))
        left.write_bytes(old)
        right.write_bytes(new)
        run("dotnet", DLL, "--pair", left, right, "--out", target)
    pair = target / "pair"
    report = verify(pair)
    check(report["Verdict"] == "Proved" and report["Reason"] == "ordered demand graphs match",
          report)
    check((pair / "before.json").read_bytes() == old and (pair / "after.json").read_bytes() == new,
          (name, "Pair changed"))
    return report


def compare(out, name, entry, *files):
    def emit(*flags):
        return run(ROOT / "give", "package", *flags, "--entry", entry, *files)
    old, new = emit(), emit("--specialize")
    check(len(old) > len(new), (entry, "Missing transformation"))
    report = proved_pair(out, name, old, new)
    print("PASS", name, entry, len(old), "->", len(new), report["AfterSha256"])
    return old, new


def columns(data):
    return [b64decode(a["bytes"], validate=True)
            for body in json.loads(data)["bodies"] for entry in body["exports"]
            for step in entry["plan"]["steps"] if "bytes" in (a := step["activity"])]


def quote(out, name, scale, *proofs):
    # Rebuild the two Shipping.Quote deployments from ModelLanguage/inference.py.
    source = out / (name + ".gv")
    source.write_text(f"""namespace Shipping;
private const int[] Rates = Append(Append(Append(int[](), 0), {scale}), {2 * scale});
public int Quote(int i) {{
    return if (i >= 0 && i < Count(Rates)) {{ Rates[i] }} else {{ -1 }};
}}
""", encoding="utf-8")
    command = [ROOT / "give", "package", "--specialize"]
    args = ["--entry", "Shipping.Quote", source]
    options = [token for path in proofs for token in ("--proofs", path)]
    before, after = run(*command, *args), run(*command, *options, *args)
    check(before != after and columns(before) == columns(after) and len(columns(after)) == 1, name)
    check(before.count(b'"ColumnGet.int"') == 1 and b'"ColumnGet.int"' not in after and
          before.count(b'"ColumnCount.int"') == after.count(b'"ColumnCount.int"') == 1, name)
    report = proved_pair(out, name, before, after)
    read, = report["IdentityReads"]
    check(report["DifferentialPairs"] == 39 and report["InconclusivePairs"] == 0 and
          (read["Count"], read["Low"], read["High"]) == (3, 0, 2) and
          read["Operation"] == ("Copy" if scale == 1 else "Add"), report)
    print("PASS", name, report["BeforeSha256"], report["AfterSha256"])


def exercise(out):
    out.mkdir()
    study(out)
    predicates = ROOT / "examples/collections/predicates"
    quote(out, "quote-ordinal", 1, predicates / "Colocated.gv")
    quote(out, "quote-rates", 2, predicates / "RateLaws.gv", predicates / "Predicates.gv")
    files = ["examples/fastid/dictionary/Encoding.gv", "examples/fastid/frozen/Alphabet.gv"]
    _, direct = compare(out, "direct", "Incursa.FastDigits.Digit",
                        "Experiments/DictionaryExamples/Direct.gv", *files)
    _, hashed = compare(out, "hashed", "Incursa.FastDigits.Digit", DICTIONARY, *files)
    check(direct == hashed, "Specialized decoder changed with the fallback library")
    before, after = compare(out, "rows", "HashTariffs.Rows", DICTIONARY,
                            "Experiments/DictionaryExamples/HashTariffs.gv")
    original = columns(before)
    check([len(b) for b in original] == [92, 92, 144] and columns(after) == original[:2],
          "Expected ordered keys and values alone after specialization")


if __name__ == "__main__":
    if len(sys.argv) == 2:
        exercise(Path(sys.argv[1]).absolute())
    elif len(sys.argv) == 1:
        with TemporaryDirectory() as temp:
            exercise(Path(temp) / "evidence")
    else:
        sys.exit("usage: check.py [NEW_DIRECTORY]")
