"""Stage from a trusted local cache, run sequentially, or independently recheck an existing capture."""
import argparse
import json
import os
import shutil
import subprocess
import sys
from pathlib import Path

import pipelines
import queens
import score
from queens import ROOT, TMP, q, require, write


def stage(cache):
    paths = [f"bots/{q.bots.PIN}.tar.gz", "dedup-reference/bin", "dedup-reference/inputs",
             "dedup-reference/build.json", "dedup-reference/roi-build.json", "dedup-reference/LICENSE",
             "dedup-aot-cache", "native-aot-packages"]
    for rel in paths:
        src, dst = cache / rel, TMP / rel
        require(not dst.exists() and src.exists(), f"expected a fresh archive and populated cache for {rel}")
        dst.parent.mkdir(parents=True, exist_ok=True)
        (shutil.copytree if src.is_dir() else shutil.copy2)(src, dst)
    require(q.digest(q.bots.OUT / f"{q.bots.PIN}.tar.gz") == q.bots.SHA, "invalid BOTS cache")
    score.packages()


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("archive", type=Path)
    mode = cli.add_mutually_exclusive_group(required=True)
    mode.add_argument("--cache", type=Path, help="trusted staged lab tmp containing both .NET caches")
    mode.add_argument("--summarize", action="store_true", help="assemble already captured reports")
    mode.add_argument("--verify", action="store_true", help="verify files and replay all checks without timing")
    args = cli.parse_args()
    archive = args.archive.resolve()
    cache = args.cache.resolve() if args.cache else None
    os.chdir(ROOT)
    if cache:
        require(not score.CARD.exists(), "use a new scratch archive")
        rev = score.source(archive)["revision"]
        stage(cache)
        os.environ.update(DOTNET_CLI_HOME=str(TMP / "cli"), TMPDIR=str(TMP) + "/", NuGetAudit="false",
                          DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true",
                          DOTNET_NOLOGO="true", MSBUILDDISABLENODEREUSE="1", UseSharedCompilation="false",
                          PYTHONDONTWRITEBYTECODE="1")
        # The imported jq helper takes an environment snapshot at import time.
        pipelines.jq.ENV.update(os.environ, DOTNET_PROCESSOR_COUNT="1", LC_ALL="C")
        subprocess.run([sys.executable, "-B", "Benchmarks/Survey/run.py", "--series-revision", rev[:7],
                        "dedup", "aotbuild", "aotcheck", "matched", "matchedaudit"], check=True)
        queens.build()
        queens.capture()
        pipelines.build()
        pipelines.capture()
    card = score.assemble(archive)
    if args.verify:
        require(json.loads(score.CARD.read_bytes()) == card, "stale or changed scorecard")
    else:
        write(score.CARD, card)
    print("PASS", len(card["rows"]), "configurations", score.CARD)


if __name__ == "__main__":
    main()
