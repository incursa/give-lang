"""Publish the shared Dedup ROI host against file references only."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
TMP = ROOT / "tmp"
RUNTIME = "10.0.16"


def sha(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--library-dir", type=Path, help="directory with existing DedupRules.dll and Monad.Runtime.dll")
    parser.add_argument("--host", type=Path, default=HERE.parent / "Dedup", help="Dedup host source directory")
    args = parser.parse_args()
    host = args.host.resolve()
    if not (host / "Roi.cs").is_file():
        parser.error("expected the Dedup host with Roi.cs")
    TMP.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=TMP, prefix="dedup-aot-build-") as directory:
        publish(Path(directory), host, args.library_dir)


def publish(work, host, source):
    env = dict(os.environ, DOTNET_CLI_HOME=str(work / "home"), TMPDIR=str(work),
               DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1", DOTNET_PROCESSOR_COUNT="2",
               DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true", DOTNET_CLI_UI_LANGUAGE="en-US",
               NUGET_PACKAGES=str(TMP / "dedup-aot-cache"), NUGET_HTTP_CACHE_PATH=str(work / "http"),
               NUGET_SCRATCH=str(TMP / "dedup-aot-scratch"), NUGET_PLUGINS_CACHE_PATH=str(work / "plugins"))

    def dotnet(*cmd):
        result = subprocess.run(["dotnet", *cmd], env=env, cwd=ROOT, text=True, stdout=subprocess.PIPE)
        if result.returncode:
            raise SystemExit(result.stdout or f"dotnet {cmd[0]} failed ({result.returncode})")
        return result.stdout.strip()

    config = work / "NuGet.Config"
    config.write_text('<configuration><packageSources><clear/><add key="public" '
                      'value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>')
    common = ["-c", "Release", "-m:2", "-nr:false", "-p:UseSharedCompilation=false",
              f"-p:RestoreConfigFile={config}"]
    rid = next(s.split()[-1] for s in dotnet("--info").splitlines() if s.strip().startswith("RID:"))
    if source is None:
        source = work / "generated"
        print(dotnet("build", "Experiments/Library/Library.csproj", *common,
                     "--artifacts-path", work / "compiler", "-o", work / "tool"))
        print(dotnet(work / "tool/Monad.Library.dll", "build", host / "Rules.msproj.json",
                     source, "--stream", "Encode"))
    # Keep build tools and unrelated assemblies out of the native compiler's reference path.
    lib = work / "lib"
    lib.mkdir()
    for dll in ("DedupRules.dll", "Monad.Runtime.dll"):
        shutil.copyfile(source / dll, lib / dll)
    published = work / "published"
    print(dotnet("publish", HERE / "Dedup.csproj", *common, "-r", rid, "--self-contained", "true",
                 f"-p:RuntimeFrameworkVersion={RUNTIME}", f"-p:LibraryDir={lib}", f"-p:DedupSource={host}",
                 "--artifacts-path", work / "artifacts", "-o", published))
    binary = published / "Dedup"
    # Run a real CIL callback before replacing a working binary. This also tests
    # native zlib loading, the ROI clocks and the trimmed JSON writer.
    probe = work / "probe.dat"
    probe.write_bytes(bytes(65536))
    row = json.loads(subprocess.check_output(
        [binary, "roi", "--input", probe, "--output", work / "probe.ddp", "--workers", "1",
         "--cuts", "serial", "--mode", "cil"], cwd=work, env=env, timeout=30))
    if (row["chunks"], row["unique"], row["compressions"]) != (2048, 1, 1):
        raise SystemExit("Unexpected result on the generated 64 KiB zero input")
    info = dict(runtime=RUNTIME, sdk=dotnet("--version"), rid=rid, native_sha256=sha(binary),
                dlls={p.name: sha(p) for p in sorted(lib.iterdir())},
                host={p.name: sha(p) for p in sorted(host.glob("*.cs"))})
    report = work / "build.json"
    report.write_text(json.dumps(info, indent=2) + "\n")
    out = TMP / "dedup-aot"
    out.mkdir(exist_ok=True)
    binary.replace(out / "Dedup")
    report.replace(out / "build.json")
    print(out / "Dedup")


if __name__ == "__main__":
    main()
