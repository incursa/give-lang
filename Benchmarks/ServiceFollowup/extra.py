"""Check only Directory and Balance from MatchedMore. No clock or timing entry point."""
import argparse
import os
from pathlib import Path
import subprocess
import sys

HERE = Path(__file__).resolve().parent
MORE = HERE.parent / "MatchedMore"
sys.path[:0] = [str(MORE), str(HERE.parent / "MatchedNext")]
import model
import run


def check(out):
    folder = out / "extra"
    folder.mkdir()
    env = dict(os.environ, DOTNET_PROCESSOR_COUNT="2", NUGET_PACKAGES=str(out / "packages"),
               TMPDIR=str(out / "temp") + "/", DOTNET_CLI_HOME=str(out / "home"),
               DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="true",
               DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true", MSBUILDDISABLENODEREUSE="1")

    def call(*args):
        if Path("/private/tmp/give-next.MXkuG1tV/HOLD").exists():
            sys.exit("HOLD")
        return subprocess.check_output(args, env=env, timeout=60)

    project = MORE / "Flows.msproj.json"
    cli = out / "build/bin/Library/release/Monad.Library.dll"
    call("dotnet", cli, "build", project, folder / "lib")
    inspection = call("dotnet", cli, "inspect", project)
    (folder / "inspect.json").write_bytes(inspection)
    original = (MORE / "Driver.cs").read_text()
    preamble, job = original.split("record struct Work", 1)
    source = preamble.split("var data =", 1)[0] + """
var data = File.ReadAllBytes(args[1]);
var job = new Job(data, args[2], args[0] == "give", true);
Console.WriteLine(job.Run().Wire());
Console.WriteLine(string.Join(',', job.Trace!));
Console.WriteLine(Convert.ToHexStringLower(SHA256.HashData(data)));
record struct Work""" + job
    run.require("Stopwatch." not in source, "unexpected clock")
    (folder / "Driver.cs").write_text(source)
    (folder / "Driver.csproj").write_bytes((MORE / "Driver.csproj").read_bytes())
    call("dotnet", "publish", folder / "Driver.csproj", "-c", "Release", "-m:2", "-nr:false", "-v:q",
         "--source", out / "feed", "-p:NuGetAudit=false", "-p:EnableSourceControlManagerQueries=false",
         "-p:UseSharedCompilation=false", f"-p:RuleDir={folder / 'lib'}", "-r", "osx-arm64",
         "--self-contained", "true", "-p:RuntimeFrameworkVersion=10.0.16", "-o", folder / "bin-out")
    routes = {e["name"]: e["cil"] for e in run.load(folder / "inspect.json")["exports"]
              if e["name"] in ("Balance", "Directory")}
    work = {}
    for case in model.cases():
        if not case.name.startswith(("directory-", "balance-")):
            continue
        expected, trace = model.oracle(case)
        path = folder / case.file
        path.write_bytes(case.data)
        for arm in run.ARMS:
            lines = call(folder / "bin-out/Driver", arm, path, case.name).decode().splitlines()
            run.require(lines == [expected, trace, case.sha], (arm, case.name, lines[0]))
        work[case.name] = dict(work=expected, input=case.sha, trace=run.sha(trace.encode()))
        print("PASS both", case.name, expected)
    run.require(len(work) == 18, "review case set")
    run.write(folder / "checks.json", dict(cases=work, routes=routes,
              source=run.digest(MORE / "Driver.cs"), wrapper=run.digest(folder / "Driver.cs")))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="prepared Quote build directory")
    check(parser.parse_args().output.resolve())
