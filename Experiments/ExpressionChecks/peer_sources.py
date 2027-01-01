# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Cross-file private generic calls through pack, link and package."""

import json
from pathlib import Path
from tempfile import TemporaryDirectory

from arrays import compile_give
from dependency_modules import client, flags, project, save
from indexing import ROOT, check
from list_sources import reissue, version
from primitives import call

SERIES = ROOT / "Experiments/ArrayExamples/Series.gv"
EXAMPLE = ROOT / "examples/collections/readings"
HISTORY, STATION, DISPLAY = (EXAMPLE / (name + ".gv") for name in ("History", "Station", "Display"))
SERIES_PIN = "d1d7dd399c112d5efadecef9003c458c98e6677682bf86fd9eefc0895e4d5335"
READINGS_PIN = "ed42674457e3ef7e8df61017e556816106346375f449c6ebcff582bf4d3f454c"


def direct(folder):
    one = project(folder, "Plain", [], "private T Id<T>(T x){return x;}", label="Helper")
    two = project(folder, "Plain", [], "public int Echo(int n){return Id<int>(n);}", label="Caller")
    app = client(folder, "Client", ["Plain"], "Echo(n)")
    data = compile_give("pack", "Plain", one, two)
    version(data, 27)
    check(compile_give("pack", "Plain", two, one) == data, "permuted helper sources")
    module = save(folder / "plain.module", data)
    compile_give("link", "--legacy-text", module.path, module.pin, app, reject="GV2125")
    compile_give("package", "--legacy-text", one, two, app, reject="GV2125")
    compile_give("project-check", "--legacy-text", "--pack", "Plain", one, two, reject="GV2125")
    # In either order, blame the malformed argument or declaration. The
    # valid call to Id<int> must not be diagnosed as chained comparisons.
    broken = project(folder, "Plain", [], "public int Echo(int n){return Id<int>(n)+F(n,,n);}", label="Broken")
    for pair in ((broken, one), (one, broken)):
        compile_give("package", app, *pair, reject="MS2005")
    for visibility in ("public", "internal"):
        bad = project(folder, "Plain", [], visibility + " T Id<T>(T x){return x;}", label="Access")
        for pair in ((bad, two), (two, bad)):
            compile_give("package", app, *pair, reject="GV2085")
    for old in (4, 11, 21, 23, 25):
        compile_give("package", *flags(reissue(folder, data, 27, old)), app, reject="GV2125")
    # Moving both declarations into one file removes the extra grammar.
    local = project(folder, "Plain", [], "private T Id<T>(T x){return x;}"
                    "public int Echo(int n){return Id<int>(n);}", label="Local")
    prior = compile_give("pack", "Plain", local)
    version(prior, 11)
    compile_give("package", *flags(reissue(folder, prior, 11, 27)), app, reject="GV2125")
    link = compile_give("link", module.path, module.pin, app)
    old = save(folder / "old.module", prior)
    check(link == compile_give("link", old.path, old.pin, app), "file move changed executable")
    print("PASS v27 cross-file helper, moved body, v11 link identity and reader restrictions")


def readings(folder):
    series = save(folder / "series.module", compile_give("pack", "Collections", SERIES))
    check(series.pin == SERIES_PIN, "series pin")
    pack = ("pack", *flags(series), "Readings")
    data = compile_give(*pack, HISTORY, STATION)
    version(data, 28)
    check(data == compile_give(*pack, STATION, HISTORY), "permuted station files")
    module = save(folder / "readings.module", data)
    doc = json.loads(data)
    check(module.pin == READINGS_PIN and doc["dependencies"] == [series.record], "readings pin")
    check(sorted(item["name"] for item in doc["exports"]) == ["Latest", "Minute"], "private exports")
    for old in (22, 24, 26):
        wrong = reissue(folder, data, 28, old)
        compile_give("package", *flags(series, wrong), DISPLAY, reject="GV2125")
    compile_give("package", "--legacy-text", *flags(series, module), DISPLAY, reject="GV2125")
    compile_give("link", module.path, module.pin, DISPLAY, reject="Missing pinned module")
    for args in (("project-check", "--pack", *pack[1:], HISTORY, STATION),
                 ("project-check", "--link", *flags(series), module.path, module.pin, DISPLAY)):
        check(compile_give(*args).startswith(b"PASS"), args)

    entries = ("--entry", "Readings.Latest", "--entry", "Readings.Minute")
    service = compile_give("package", *entries, SERIES, STATION, HISTORY)
    check(service == compile_give("package", *entries, *flags(series), HISTORY, STATION), "source library")
    package = ("package", "--entry", "Display.main")
    display = compile_give(*package, STATION, HISTORY, SERIES, DISPLAY)
    check(display == compile_give(*package, *flags(module, series), DISPLAY), "sealed display")
    linked = compile_give("link", *flags(series), module.path, module.pin, DISPLAY)
    inputs = [-(1 << 31), -1, 0, 1, 42, 99, (1 << 31) - 1]
    rows = [("Display.main", [str(n)], str(42 if n < 0 else n), None) for n in inputs]
    station = [("Readings.Latest", args, value, None) for _, args, value, _ in rows]
    station.extend(("Readings.Minute", [str(n)], "15" if n < 0 else "30", None) for n in inputs)
    for name, artifact, cases in [("service", service, station), ("package", display, rows), ("link", linked, rows)]:
        plan = folder / (name + ".json")
        plan.write_bytes(artifact)
        call(plan, cases, scalar=name == "link")
    print("PASS v28 two-file meter library, direct and sealed entry bytes, 56 checked and prepared replies")


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        direct(Path(directory))
        readings(Path(directory))
