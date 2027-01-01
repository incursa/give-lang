"""Alternate Release LogScan deployments. Use only with trusted local checkouts."""
import hashlib
import json
import os
from pathlib import Path
import platform
import resource
import statistics
import subprocess
import sys
import tempfile
import time

root = Path(__file__).resolve().parents[2]
if len(sys.argv) != 2 or Path(sys.argv[1]).resolve() == root:
    sys.exit("Supply a separate checkout of 272e254.")
previous = Path(sys.argv[1]).resolve()
(root / "tmp").mkdir(exist_ok=True)
digest = lambda data: hashlib.sha256(data).hexdigest()
commands = {}
env = os.environ | {"DOTNET_PROCESSOR_COUNT": "4"}
report = dict(platform=platform.platform(), tiering=env.get("DOTNET_TieredCompilation", "default"),
              processors=4, sdk=subprocess.check_output(
    ["dotnet", "--version"], text=True).strip(), artifacts={}, cases=[])
with tempfile.TemporaryDirectory(dir=root / "tmp") as folder:
    work = Path(folder)
    for name, repo in (("batch", previous), ("pipeline", root)):
        out = work / name
        project = repo / "Benchmarks/LogScan"
        subprocess.run(["dotnet", "build", project, "-c", "Release", "--artifacts-path", out,
                        "-m:2", "-v:q"], cwd=repo, check=True, stdout=sys.stderr, env=env, timeout=120)
        app = out / "bin/LogScan/release"
        report["artifacts"][name] = {p.name: digest(p.read_bytes()) for p in app.glob("*.dll")}
        commands[name] = ["dotnet", app / "LogScan.dll"]
        if name == "batch":
            commands[name].append(project / "records.json")
    block = b"".join(b"%d example\r\n" % k for k in range(100, 600))
    source = work / "log"
    for blocks in (300, 3000):
        data = block * blocks
        source.write_bytes(data)
        expected = dict(other=300 * blocks, client=100 * blocks, server=100 * blocks, trace=None)
        trials = []
        for index in range(-1, 8):
            for name in (("batch", "pipeline") if index % 2 == 0 else ("pipeline", "batch")):
                before = resource.getrusage(resource.RUSAGE_CHILDREN)
                start = time.perf_counter_ns()
                raw = subprocess.check_output([*commands[name], source], cwd=work, env=env, timeout=30)
                elapsed = time.perf_counter_ns() - start
                after = resource.getrusage(resource.RUSAGE_CHILDREN)
                if json.loads(raw) != expected:
                    raise RuntimeError("Incorrect status counts")
                cpu = after.ru_utime + after.ru_stime - before.ru_utime - before.ru_stime
                trials.append(dict(name=name, trial=index, wallMs=elapsed / 1e6, cpuMs=cpu * 1000))
        medians = {name: {key: statistics.median(r[key] for r in trials
                    if r["trial"] >= 0 and r["name"] == name) for key in ("wallMs", "cpuMs")}
                    for name in commands}
        report["cases"].append(dict(records=blocks*500, sha256=digest(data), expected=expected,
                                    trials=trials, medians=medians))
print(json.dumps(report, indent=2))
