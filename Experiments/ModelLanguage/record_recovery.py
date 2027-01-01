# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run after building Library, ModelTool and RequestHost (as in check.sh)."""
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory

from columns import require
from lines import HOST, convert

SOURCE = """namespace Study;
private record Pair { int x; int y; }
private PairResult Try(int n) { return Attempt(Pair(7,8/n)); }
public serial int main(int n) {
    var r=Try(n);
    return r.error*100+r.ok*10+Attempt(r.value.x).error;
}
public int Read(int n,int d) { var p=Recover(Pair(7,8/n),Pair(19,1/d)); return p.x; }
public int Plain(int n) { var p=Pair(7,8/n); return p.x; }
"""

# Independent Read. Observe both fields before choosing x, including y of
# the fallback only if the first record failed. No result wrapper needed.
LISTING = b"""give.model.0 checked.recovery.1
record Study.Pair(x: i32, y: i32)

export Study.Read(%1: i32, %2: i32) -> i32
  %3: i32 = const 7
  %4: i32 = const 8
  %5: i32 = div.checked(%4, %1)
  %6: Study.Pair = make(%3, %5)
  %7: i32 = field x(%6)
  %8: i32 = field y(%6) after (%7)
  %9: i32 = error(%8)
  %10: i32 = const 19
  %11: i32 = const 1
  %12: i32 = div.checked(%11, %2) when (+%9)
  %13: i32 = copy(%10) when (+%9) after (%12)
  %14: i32 = select(%9, %13, %7)
  result %14
end
"""
READ = [("Read", [0, 1], "19", None), ("Read", [0, 0], None, "DivisionByZero"),
        ("Read", [1, 0], "7", None), ("Read", [1, 1], "7", None)]
# 204 encodes DivisionByZero (2), ok=0 and a denied value projection (4).
ALL = READ + [("main", [0], "204", None), ("main", [1], "10", None), ("Plain", [0], "7", None)]


def check(folder, listing, cases, original=None):
    binary = convert(folder, "gasm", listing, "gmb", "recovery")
    data = convert(folder, "gmb", binary, "json", "recovery")
    require(json.loads(data)["schema"] == "give.entries.v12", "expected recovery profile")
    if original is not None:
        require(data == original, "package changed on GML round trip")
    model = folder / "study.json"
    model.write_bytes(data)
    frames = "".join(json.dumps(dict(id=str(i), entry="Study." + name, args=list(map(str, args)))) + "\n"
                     for i, (name, args, _, _) in enumerate(cases))
    expected = [dict(id=str(i), value=value, failure=error, calls=[], publication=None)
                for i, (_, _, value, error) in enumerate(cases)]
    for flags in ([], ["--checked"]):
        out = subprocess.check_output(["dotnet", HOST, "--serve", model, *flags],
                                      input=frames.encode(), timeout=30)
        rows = [json.loads(line) for line in out.splitlines()]
        require(rows == expected, (flags, rows, expected))


if __name__ == "__main__":
    with TemporaryDirectory() as temp:
        folder = Path(temp)
        check(folder, LISTING, READ)
        source = folder / "Study.gv"
        source.write_text(SOURCE, encoding="utf-8")
        package = subprocess.check_output(["dotnet", sys.argv[1], "package", source], timeout=30)
        check(folder, convert(folder, "json", package, "gasm", "recovery"), ALL, package)
        print("GML record recovery passed independent and Give cases in both runners")
