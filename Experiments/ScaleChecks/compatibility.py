# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Release controls for pre-selection source bundles and transform consumers."""
from hashlib import sha256
import json
import runpy
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from replay import LIB, ROOT, RUNNER, check, repeated, run, write_source


# Literal bytes from the signed 412093c implementation. Preserve even the
# uncalled function and the unused (and sometimes failing) divide in v5.
SOURCE = """namespace Audit;
import Give.Console;
private int Hidden(int n){return n+1;}
public int main(int n){
    var unused=1/n;
    var total=0;
    for(var k=0;k<n;k++){
        if(k==2){break;}
        Console.WriteLine(FormatInt(k));
        total=total+1;
    }
    return total;
}
"""
OLD_PLAN = "3cddb6eefb3524ddd2831873e65353bc93d3e00b45ff201833c6c94ed6c8f9b6"
PREVIEW = runpy.run_path(str(ROOT / "Experiments/DeveloperPreview/tools.py"))


def loop(folder):
    source = write_source(folder, "Audit", SOURCE)
    cases = [dict(input="0", stdout="", exit=0), dict(input="4", stdout="0\n1\n", exit=2)]
    source.with_suffix(".gv.tests.json").write_text(json.dumps(dict(schema="give.tests.v1", cases=cases)))
    for original, version in ((True, 5), (False, 6)):
        target = folder / f"layout-{version}.zip"
        PREVIEW["main"]("bundle", source, target, replay=original)
        PREVIEW["main"]("verify", target)
        with ZipFile(target) as z:
            manifest = json.loads(z.read("bundle.json"))
            raw = z.read("plan.json")
        check(manifest["schema"] == f"give.bundle.v{version}", "incorrect rebuild mode")
        names = [body["exports"][0]["name"] for body in json.loads(raw)["bodies"]]
        check(("Audit.Hidden" in names) == original and "Audit.Loop0" in names, names)
        check((b'"Div"' in raw) == original, "unused divide")
        # The compiler's trailing newline follows the host's text convention.
        normalized = raw.rstrip(b"\r\n") + b"\n"
        check((sha256(normalized).hexdigest() == OLD_PLAN) == original, "v5 plan drift")
    print("PASS pinned v5 source and v6 closure, removed hidden helper, live step and ordered writes")


def transform(folder):
    source = write_source(folder, "Repeat", repeated(6))
    cases = [dict(input="4", value="960"), dict(input="2147483647", failure="Overflow")]
    source.with_suffix(".gv.tests.json").write_text(json.dumps(dict(schema="give.tests.v1", cases=cases)))
    PREVIEW["main"]("test", source)
    info = json.loads(run(LIB, "project-inspect", source)[0])
    check(info["version"] == "give.transform.v1" and len(info["dependencies"]) == 7, info)
    check(run(LIB, "project-trace", source, allowed="Retained replay")[1], "pretended trace")
    check(run(LIB, "project-plan", "--rebuild-original", source, allowed="MS5111")[1], "rewritten history")
    raw = run(LIB, "project-plan", source)[0]
    model = folder / "transform.json"
    model.write_bytes(raw)
    check(json.loads(run(RUNNER, model, "-", data=b"4")[0]) == "960", "int treated as status")
    check(run(RUNNER, "--transform-outcome", model, "-", data=b"invalid", allowed="Expected a signed decimal int")[0] is None,
          "bad input was treated as a supported program failure")
    print("PASS retained transform inspection, typed output, checked faults and original limits")


if __name__ == "__main__":
    with TemporaryDirectory() as work:
        loop(Path(work))
        transform(Path(work))
