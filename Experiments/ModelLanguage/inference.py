# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run python3 -B Experiments/ModelLanguage/inference.py after the Release Library, ModelTool and RequestHost builds."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

from specialize import HOST, LIB, MODEL, ROOT, require, run


def write(path, text):
    path.write_text(text, encoding="utf-8")
    return path


def replace(source, old, new):
    require(old in source, ("fixture changed", old))
    return source.replace(old, new)


def renamed(source):
    return replace(replace(source, "ForAll", "EveryRow"), "InBounds", "HasRow")


def js_model(name):
    return subprocess.check_output(["node", ROOT / "Experiments/PipelineJS/theorems.cjs", name])


def check_proofs(folder, fixtures, readers):
    arithmetic = """namespace Check.Arithmetic;
public theorem KeepLeft(int x) proves x + 0 == x { rewrite forward; }
"""
    keep = write(folder / "Keep.gv", arithmetic)
    direct = write(folder / "Direct.gv", replace(arithmetic, "rewrite", "by AddZero(x); rewrite"))
    require(run(LIB, "proofs", keep) == run(LIB, "proofs", direct) == js_model("keep"), "AddZero")

    predicates = fixtures / "Predicates.gv"
    ordinal = fixtures / "Colocated.gv"
    rates = fixtures / "RateLaws.gv"
    helpers = predicates.read_text(encoding="utf-8")
    laws = rates.read_text(encoding="utf-8")
    alternate = write(folder / "Rows.gv", renamed(helpers))
    for name, src, index, deps in (("ordinal", ordinal, "i", ()), ("rates", rates, "x", (predicates,))):
        wire = js_model(name)
        foreign = folder / (name + ".json")
        foreign.write_bytes(wire)
        text = src.read_text(encoding="utf-8")
        step = f"by Instantiate(0, {index}, 1);\n    rewrite forward;"
        explicit = write(folder / (name + "Explicit.gv"), replace(text, "rewrite forward;", step))
        other = write(folder / (name + "Renamed.gv"), renamed(text))
        inputs = [(src, *deps), (explicit, *deps), (other, alternate) if deps else (other,), (foreign,)]
        for files in inputs:
            require(run(LIB, "proofs", *files) == wire, ("proof bytes", files))
        # Automatic inference belongs to the source frontend. The neutral
        # reader must still reject a missing derivation.
        model = json.loads(wire)
        model["theorems"][0]["steps"] = []
        missing = write(folder / (name + "Missing.json"), json.dumps(model))
        run(LIB, "proofs", missing, reject=b"no derivation")
        print(name, len(wire), sha256(wire).hexdigest())
        check_quote(folder, name, inputs, readers)

    run(LIB, "proofs", rates, reject=b"RateLaws.gv")
    run(LIB, "proofs", rates, alternate, reject=b"RateLaws.gv")
    wrong = write(folder / "Wrong.gv", replace(laws, "rates[x] == x + x", "rates[x] == x + 7"))
    run(LIB, "proofs", wrong, predicates, reject=b"GV2115")
    # These helpers remain valid programs. Their spelling cannot certify
    # the original symbolic premise once the implementation changes.
    for name, before, after, case in [
        ("Reversed", "!predicate(j)", "predicate(j)", ("Matches", [6], False)),
        ("Opaque", "i >= 0 && i < Count(values)", "true", ("ValidRow", [-1], True)),
        ("OffByOne", "i < Count(values)", "i <= Count(values)", ("ValidRow", [3], True)),
    ]:
        altered = write(folder / (name + ".gv"), replace(helpers, before, after))
        raw = run(LIB, "package", altered, fixtures / "RateChecks.gv")
        replay(folder / name, readers, raw, {1: [case]})
        run(LIB, "proofs", rates, altered, reject=b"GV2115")
    return alternate


def check_quote(folder, name, inputs, readers):
    # Keep the dynamic count guard and require only the read to disappear.
    scale = 1 if name == "ordinal" else 2
    src = write(folder / (name + "Quote.gv"), f"""namespace Shipping;
private const int[] Rates = Append(Append(Append(int[](), 0), {scale}), {scale * 2});
public int Quote(int i) {{
    return if (i >= 0 && i < Count(Rates)) {{ Rates[i] }} else {{ -1 }};
}}
""")

    def compile_with(files):
        options = [arg for path in files for arg in ("--proofs", path)]
        return run(LIB, "package", "--specialize", *options, "--entry", "Shipping.Quote", src)

    before = compile_with([])
    after = compile_with(inputs[0])
    require(before.count(b'"ColumnGet.int"') == 1 and b'"ColumnGet.int"' not in after, name)
    require(before.count(b'"ColumnCount.int"') == after.count(b'"ColumnCount.int"') == 1, name)
    for files in inputs[1:]:
        require(compile_with(files) == after, (name, "specialization differs", files))
    cases = {0: [("Quote", [i], str(i * scale if 0 <= i < 3 else -1))
                 for i in (-2147483648, -1, 0, 1, 2, 3, 2147483647)]}
    for suffix, raw in (("Before", before), ("After", after)):
        replay(folder / (name + suffix), readers, raw, cases)


# RequestHost uses decimal strings for int inputs. Include a successful
# request after a failed callback, and boundary budgets for early exit.
CASES = {
    0: [("Built", [], True), ("Vacuous", [0], True),
        *(("ValidRow", [i], 0 <= i < 3) for i in (-2147483648, -1, 0, 1, 2, 3, 2147483647)),
        ("UntilMiss", [0, 0], "IterationLimit")],
    1: [("UntilMiss", [0, 0], False), ("UntilMiss", [1, 0], "DivisionByZero"),
        ("UntilMiss", [1, 1], "IterationLimit"), ("UntilMiss", [2, -1], False)],
    3: [("UntilMiss", [2, 1], False), ("UntilMiss", [3, 1], True), ("Matches", [6], "IterationLimit")],
    4: [("Matches", [6], True), ("Matches", [7], False), ("Matches", [-2147483648], False),
        ("UntilMiss", [0, 0], False), ("UntilMiss", [-1, 0], "DivisionByZero"), ("Matches", [6], True)],
}


def serve(host, path, cases):
    for visits, rows in cases.items():
        data = b"".join((json.dumps(dict(id=str(i), entry="Shipping." + name, args=list(map(str, args))))
                         + "\n").encode() for i, (name, args, _) in enumerate(rows))
        for mode in (["--checked"], []):
            output = run(host, "--serve", path, "--workers", "1", "--iteration-limit", str(visits), *mode, data=data)
            replies = [json.loads(line) for line in output.splitlines()]
            require(len(replies) == len(rows), (path, mode, visits, len(replies)))
            for i, (case, reply) in enumerate(zip(rows, replies)):
                expected = case[2]
                error = expected if expected in ("DivisionByZero", "IterationLimit") else None
                if error == "IterationLimit":
                    require(reply.pop("detail", ""), "missing quota detail")
                value = None if error else expected
                require(type(reply.get("value")) is type(value) and
                        reply == dict(id=str(i), value=value, failure=error, calls=[], publication=None),
                        (path, mode, visits, case, reply))


def replay(folder, readers, raw, cases):
    folder.mkdir()
    original, listing, compact, decoded = (folder / name for name in
                                           ("package.json", "view.gasm", "model.gmb", "read.json"))
    original.write_bytes(raw)
    require(json.loads(raw)["schema"] == "give.entries.v15", "expected column operations")
    for source, dest in ((original, listing), (listing, compact), (compact, decoded)):
        run(readers / MODEL, "columns", source, dest)
    require(listing.read_bytes().startswith(b"give.model.0 checked.columns.1\n") and
            compact.read_bytes().startswith(b"GML\0\x0f") and decoded.read_bytes() == raw, "GML round trip")
    for path in (original, decoded):
        serve(readers / HOST, path, cases)
    print(folder.name, len(raw), sha256(raw).hexdigest())


def test(folder, readers, fixtures):
    alternate = check_proofs(folder, fixtures, readers)
    checks = fixtures / "RateChecks.gv"
    other = write(folder / "Other.gv", renamed(checks.read_text(encoding="utf-8")))
    for name, helpers, src in (("ordinary", fixtures / "Predicates.gv", checks), ("renamed", alternate, other)):
        # The three Rates rows are visited at compile time. Empty needs no visits.
        run(LIB, "package", "--const-iterations", "2", helpers, src, reject=b"GV2080")
        raw = run(LIB, "package", "--const-iterations", "3", helpers, src)
        require(raw == run(LIB, "package", helpers, src), (name, "constant budget"))
        replay(folder / name, readers, raw, CASES)
    print("PASS inferred, explicit and JS evidence, ordinary predicates through GML in both service modes")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--fixtures", type=Path, default=ROOT / "examples/collections/predicates")
    parser.add_argument("--readers", type=Path, default=ROOT)
    args = parser.parse_args()
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(prefix="inference.", dir=ROOT / "tmp") as tmp:
        test(Path(tmp), args.readers.resolve(), args.fixtures.resolve())
