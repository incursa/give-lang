# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Focused translation replay for LimitChecks, using prebuilt Release tools."""
from pathlib import Path
from tempfile import TemporaryDirectory
import json
import sys

from check import DLL, ROOT, check, columns, run, verify

LIBRARY = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"


def compare(out, name, before, after, status=0):
    dest = out / name
    with TemporaryDirectory(dir=out) as tmp:
        a, b = Path(tmp) / "a", Path(tmp) / "b"
        a.write_bytes(before)
        b.write_bytes(after)
        run("dotnet", DLL, "--pair", a, b, "--out", dest, status=status)
    pair = dest / "pair"
    report = verify(pair)
    check(report["Verdict"] == {0: "Proved", 2: "Counterexample", 3: "Unknown"}[status]
          and "contradicted" not in report["Reason"] and not report["InconclusivePairs"], report)
    check((pair / "before.json").read_bytes() == before and (pair / "after.json").read_bytes() == after,
          "changed artifacts")
    print(name, report["Verdict"], report["Reason"], report["DifferentialPairs"])
    return report


def exercise(out):
    out.mkdir()
    law = out / "Laws.gv"
    offset = "+1" * 10
    law.write_text(f"""namespace Limit.Laws;
import Give.Predicates;
public theorem Rate(int[] a, int k) proves a[k] == k{offset} {{
    requires ForAll<int>(a, (int i) => a[i] == i{offset});
    requires InBounds<int>(a, k);
    rewrite forward;
}}
""", encoding="utf-8")

    def emit(count, mode, add="r=r+1;"):
        source = out / f"{mode}-{count}.gv"
        spare = ", int spare" if mode == "spare" else ""
        fallback = "if(n<0){1/0}else{2147483647+n}" if mode == "trap" else "0"
        source.write_text(f"""namespace Limit;
private const int[] Data=Append(Append(int[](),10),11);
public int Main(int n{spare}) {{
    var r=if(n>=0 && n<2){{Data[n]}}else{{ {fallback} }};
    {add * count}
    return r;
}}
""", encoding="utf-8")
        cmd = ["dotnet", LIBRARY, "package", "--specialize"]
        files = ["--entry", "Limit.Main", source]
        return (run(*cmd, *files),
                run(*cmd, "--proofs", "examples/collections/predicates/Predicates.gv",
                    "--proofs", law, *files))

    def prove(count, mode, bodies, size=None):
        before, after = emit(count, mode)
        check(len(columns(before)) == 1 and not columns(after), "missing read rewrite")
        plans = [b["exports"][0]["plan"] for b in json.loads(after)["bodies"]]
        check(len(plans) == bodies and (size is None or len(plans[0]["steps"]) == size), mode)
        report = compare(out, f"{mode}-{count}", before, after)
        read, = report["IdentityReads"]
        check((read["Count"], read["Low"], read["High"], read["Operation"]) == (2, 0, 1, "Add")
              and report["DifferentialPairs"] == (78 if mode == "spare" else 39), report)
        return before, after

    prove(112, "plain", 1, 255)
    spare, compact = prove(112, "spare", 1, 256)
    prove(109, "trap", 1, 256)
    for mode, count in (("plain", 125), ("trap", 121)):
        prove(count, mode, 2)
        prove(251, mode, 3)
    before, after = prove(113, "plain", 1, 257)
    check(before != after, "expected a wider proved rewrite")
    compare(out, "ordinary", before, before)

    # Redirect every use, then just the arithmetic operand. Both are well typed.
    for name, old in [("swap", b'"inputs":[1,'), ("wrong-row", b'"name":"Add","type":"int","inputs":[1,')]:
        wrong = compact.replace(old, old.replace(b"[1,", b"[2,"))
        witness = compare(out, name, spare, wrong, 2)["Witness"]
        check(witness["Input"] != witness["SecondInput"], witness)

    # Widen the hit range to include the first miss.
    bound = b'"literal":2}'
    check(compact.count(bound) == 1, "expected one upper bound")
    wider = compact.replace(bound, b'"literal":3}')
    check(compare(out, "guard", spare, wider, 2)["Witness"]["Input"] == 2, "lost guard")

    # At spare=77 the changed candidate returns a different value. This
    # input is absent from replay, so it must still fail structural comparison.
    source = out / "spare-112.gv"
    rare = out / "rare.gv"
    rare.write_text(source.read_text(encoding="utf-8").replace(
        "return r;", "return if(spare==77){0}else{r};"), encoding="utf-8")
    changed = run("dotnet", LIBRARY, "package", "--specialize", "--entry", "Limit.Main", rare)
    check(compare(out, "unsampled", spare, changed, 3)["Reason"] == "different demand graphs",
          "sample agreement must not prove an unseen branch")

    # Change an arithmetic predecessor in the last continuation.
    split = out / "trap-251/pair"
    original, optimized = [(split / (key + ".json")).read_bytes() for key in ("before", "after")]
    prefix, one, tail = optimized.rpartition(b'"literal":1}')
    check(one and b'Continuation.' in prefix, "missing continuation literal")
    overflow = prefix + b'"literal":2147483647}' + tail
    check(compare(out, "overflow", original, overflow, 2)["Witness"]["After"]["Outcome"] == "Overflow",
          "missed overflow")
    fault = optimized.replace(b'"name":"Div"', b'"name":"Add"')
    check(compare(out, "lost-fault", original, fault, 2)["Witness"]["Before"]["Outcome"] == "DivisionByZero",
          "missed failure")

    # Same arithmetic values, opposite nesting. The recursive side remains bounded.
    right = emit(112, "right", "r=1+r;")
    check(compare(out, "right-depth", *right, 3)["Reason"] == "expansion depth", "unchecked depth")


if __name__ == "__main__":
    exercise(Path(sys.argv[1]).resolve())
