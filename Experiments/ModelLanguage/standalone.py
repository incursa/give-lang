# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build, author, edit and run checked models with no Give frontend or source files."""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
PROJECTS = ("Computation", "Runtime", "MapExecution", "ModelLanguage/Codec", "ModelLanguage/Checks",
            "ModelLanguage/Tool")
ASSEMBLIES = {"Monad.Computation", "Monad.Runtime", "Monad.MapExecution", "Monad.ModelLanguage",
              "ModelLanguageChecks"}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def conversions(folder, feed):
    subprocess.run(["dotnet", "build", "ModelLanguage/Tool", "-c", "Release", "-m:1", "-v:q",
                    "-nr:false", "-p:NuGetAudit=false", "--source", str(feed)], cwd=folder, check=True)
    binary = folder / "ModelLanguage/Tool/bin/Release/net10.0"
    require({p.stem for p in binary.glob("*.dll")} == {"ModelTool", "Monad.Computation", "Monad.ModelLanguage"},
            "Converter must be independent of the compiler, runtime and executor")

    def convert(profile, source, output, rejection=None):
        command = ["dotnet", binary / "ModelTool.dll", profile, source, output]
        p = subprocess.run(command, cwd=folder, capture_output=True, timeout=20)
        require(not p.stdout and b"Unhandled exception" not in p.stderr, p)
        if rejection is None:
            require(p.returncode == 0 and not p.stderr, p)
        else:
            require(p.returncode in (1, 2) and rejection in p.stderr, p)

    # No Give projects are copied. Cross-check the independent producer
    # and the listing against the same validated entry package.
    convert("linked", "quota-python.gmb", "quota.json")
    convert("linked", "quota.json", "quota-canonical.gasm")
    convert("linked", "quota-canonical.gasm", "quota.gmb")
    require((folder / "quota.gmb").read_bytes() == (folder / "quota-python.gmb").read_bytes(),
            "Changed independent linked program")
    require((folder / "quota-canonical.gasm").read_bytes() == (folder / "models/Quota.gasm").read_bytes(),
            "Changed independent linked listing")
    guests = folder / "guests.gmb"
    guests.write_bytes(subprocess.check_output(
        [sys.executable, "-E", "-S", "-B", "author.py", "--guests"], cwd=folder))
    convert("owned", guests, "guests.gasm")
    convert("owned", guests, "guests.json")
    formats = [".gmb", ".gasm", ".json"]
    for source in formats:
        for target in formats:
            out = folder / ("converted from " + source + target)
            convert("owned", guests.with_suffix(source), out)
            require(out.read_bytes() == guests.with_suffix(target).read_bytes(), (source, target))

    convert("numeric", "constant.json", "from json.gmb")
    require((folder / "from json.gmb").read_bytes() == (folder / "models/constant.gmb").read_bytes(),
            "Original profile changed")
    sentinel = folder / "existing.gasm"
    sentinel.write_bytes(b"do not replace")
    convert("owned", guests, sentinel, b"already exists")
    require(sentinel.read_bytes() == b"do not replace", "Existing file replaced")
    # Competing writers may both validate, but only one can own the output.
    target = folder / "concurrent.gmb"
    writers = [subprocess.Popen(["dotnet", binary / "ModelTool.dll", profile, source, target],
                                cwd=folder, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
               for profile, source in [("owned", "guests.json"), ("numeric", "constant.json")] * 2]
    for writer in writers:
        stdout, stderr = writer.communicate(timeout=20)
        require(not stdout and writer.returncode in (0, 1) and not b"Unhandled exception" in stderr, stderr)
    winners = [i for i, writer in enumerate(writers) if writer.returncode == 0]
    require(len(winners) == 1, "Expected one successful writer")
    winner = guests if winners[0] % 2 == 0 else folder / "from json.gmb"
    require(target.read_bytes() == winner.read_bytes(), "Competing conversion changed the winner")

    saved = guests.read_bytes()
    convert("owned", guests, guests, b"already exists")
    require(guests.read_bytes() == saved, "Input replaced")
    out = folder / "bad.json"
    convert("numeric", "quota.gmb", out, b"profile")
    convert("owned", "quota.json", out, b"linked scalar library")
    convert("linked", "guests.json", out, b"requires a scalar library")
    convert("linked", "guests.gasm", out, b"line 1")
    convert("numeric", guests, out, b"profile")
    convert("numeric", "guests.json", out, b"Unsupported type")
    convert("owned", "models/constant.gmb", out, b"profile")
    convert("legacy", guests, out, b"Usage")
    convert("owned", "guests.gasm", "bad.gv", b"Expected .json")
    (folder / "short.gmb").write_bytes(saved[:-1])
    convert("owned", "short.gmb", out, b"at byte")
    (folder / "bad.gasm").write_text("give.model.0 checked.owned.1\nbogus")
    convert("owned", "bad.gasm", out, b"line 2")
    (folder / "oversize.gmb").write_bytes(bytes((16 << 20) + 1))
    convert("owned", "oversize.gmb", out, b"Expected GML prototype")
    require(not out.exists() and not (folder / "bad.gv").exists(), "A failed conversion left output")
    print("PASS model tool, isolated build, 9 owned conversions, numeric compatibility and rejected writes")


def run(folder):
    # No parent project, compiled assembly, Give fixture or previous build
    # output. Runtime embeds the same character data as the JS host.
    # Take just those inputs without bringing in that host or its sources.
    resources = folder / "ConsolePortable"
    resources.mkdir()
    for name in ("unicode17.json", "Unicode-LICENSE.txt"):
        shutil.copyfile(HERE.parent / "ConsolePortable" / name, resources / name)
    # Runtime links this stream implementation without referencing the runner.
    output = Path("RecordRunner/UnixOutput.cs")
    (folder / output.parent).mkdir()
    shutil.copyfile(HERE.parent / output, folder / output)
    for name in PROJECTS:
        out = folder / name
        out.mkdir(parents=True)
        project = HERE.parent / name
        for source in project.rglob("*"):
            relative = source.relative_to(project)
            if {"bin", "obj"}.intersection(relative.parts):
                continue
            if source.suffix == ".cs" or (source.suffix == ".csproj" and source.parent == project):
                target = out / relative
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(source, target)
    shutil.copyfile(HERE / "author.py", folder / "author.py")
    feed = folder / "empty-feed"
    feed.mkdir()
    subprocess.run(["dotnet", "build", "ModelLanguage/Checks", "-c", "Release", "-m:1", "-v:q",
                    "-nr:false", "-p:NuGetAudit=false", "--source", str(feed)], cwd=folder, check=True)
    binary = folder / "ModelLanguage/Checks/bin/Release/net10.0"
    require({p.stem for p in binary.glob("*.dll")} == ASSEMBLIES, "Unexpected model tool dependencies")
    require((binary / "Unicode-LICENSE.txt").read_bytes() == (resources / "Unicode-LICENSE.txt").read_bytes(),
            "Missing character data notice in execution artifacts")
    tool = ["dotnet", binary / "ModelLanguageChecks.dll"]

    for listing in ("Quota.gasm", "Share.gasm"):
        shutil.copyfile(HERE / "examples" / listing, folder / listing)
    (folder / "quota-python.gmb").write_bytes(subprocess.check_output(
        [sys.executable, "-E", "-S", "-B", "author.py", "--quota"], cwd=folder))
    subprocess.run([*tool, "check-linked", "Quota.gasm", "quota-python.gmb", "models"], cwd=folder, check=True)
    for mode in ("constant", "header"):
        data = subprocess.check_output([sys.executable, "-E", "-S", "-B", "author.py", "--quote", mode], cwd=folder)
        (folder / (mode + ".json")).write_bytes(data)
    subprocess.run([*tool, "roundtrip", "models", "constant.json", "header.json"], cwd=folder, check=True)
    models = folder / "models"
    original = (models / "constant.gasm").read_bytes()
    before, after = b"add.checked(%1, %3)", b"add.checked(%1, %2)"
    require(original.count(before) == 1, "Expected a single fee use")
    (folder / "edited.gasm").write_bytes(original.replace(before, after))
    subprocess.run([*tool, "roundtrip", "models", "edited.gasm"], cwd=folder, check=True)
    for ext in (".gmb", ".gasm", ".json"):
        require((models / ("edited" + ext)).read_bytes() == (models / ("header" + ext)).read_bytes(),
                "Edited assembly and independently authored model differ in " + ext)

    cases = [
        ("constant", "Fixed", "1", "-", "fail", 105, None, ["Authorize", "Publish"]),
        ("constant", "Live", "1", "2147483647", "9", None, "overflow", ["Authorize"]),
        ("edited", "Live", "1", "100", "9", 109, None, ["Authorize", "Header", "Publish"]),
        ("edited", "Live", "0", "100", "fail", -1, None, ["Authorize"]),
        ("edited", "Live", "1", "100", "fail", None, "Header", ["Authorize", "Header"]),
    ]
    for model, route, approval, amount, header, value, failure, calls in cases:
        def replay(ext):
            return json.loads(subprocess.check_output([*tool, "replay", models / (model + ext),
                              "Api." + route, approval, amount, header], cwd=folder))
        doc = replay(".gmb")
        require(doc == replay(".gasm") == replay(".json"), "Analysis or execution changed on round trip")
        facts = doc["analysis"]
        call, = facts["directCalls"]
        add, = call["checks"]
        require(facts["result"] == 7 and facts["completion"] == [5] and not facts["truncated"] and
                call["requiredArguments"] == ([0] if model == "constant" else [0, 1]) and
                add["operation"] == "Add" and add["proven"] == (route == "Fixed"), "Different demand or proof")
        published = value if "Publish" in calls else None
        expected = dict(result=dict(value=value, fault=failure), calls=calls, attempt=published, published=published)
        require(doc["observed"] == dict(checkedRun=expected, proofGuided=expected), "Different calls or publication")
    print("PASS standalone Python producer, textual edit, checked bytes, 5 scenarios × 3 formats × 2 modes")
    conversions(folder, feed)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--keep", type=Path, help="Retain a runnable project in a new directory")
    args = parser.parse_args()
    if args.keep:
        try:
            args.keep.mkdir(parents=True)
        except OSError as error:
            parser.error(f"Choose a new directory for --keep. {error}")
        run(args.keep.resolve())
    else:
        tmp = HERE.parents[1] / "tmp"
        tmp.mkdir(exist_ok=True)
        with TemporaryDirectory(prefix="model only ", dir=tmp) as scratch:
            run(Path(scratch))
