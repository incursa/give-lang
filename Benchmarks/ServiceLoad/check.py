"""Untimed. Reuse the integrated Balance checks and replay all requests on a logical clock."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys

from oracle import ARMS, require, verify_simulation


def digest(content):
    return hashlib.sha256(content).hexdigest()


def check(folder, rt, manifest, trusted_sha):
    require(rt in ("jit", "aot"), "unknown mode")
    require(digest(manifest.read_bytes()) == trusted_sha, "integrated manifest digest")
    pins = json.loads(manifest.read_bytes())
    checks = pins["checks"]["ordinary"]["final"]["balance"]["controls"][rt]
    expected = pins["pins"]["ordinary"]["final"]["drivers"]["balance"]
    for name in ("Monad.Runtime.dll", "MatchedFlows.dll"):
        require(digest((folder / "jit" / name).read_bytes()) == expected["files"]["jit"][name], name)
    hold = Path(os.environ["GIVE_LAB_HOLD"])
    require(hold.is_absolute(), "explicit external hold")
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("DOTNET_", "COMPLUS_", "DYLD_"))}
    env.update(DOTNET_PROCESSOR_COUNT="1", DOTNET_TieredCompilation="0")
    exe = folder / rt / "ServiceLoad"

    def call(*args):
        require(not hold.exists(), "HOLD")
        p = subprocess.run([exe, *args], cwd=folder, env=env, text=True, capture_output=True, timeout=45)
        require(p.returncode == 0 and not p.stderr, (rt, args, p.returncode, p.stderr[:400]))
        return p.stdout

    require(call("controls").splitlines() == checks, "control drift")
    rows = {}
    for mode in ("completed", "held"):
        for arm in ARMS:
            result = call("simulate", mode, arm)
            evidence = verify_simulation(result, mode, rt, arm)
            rows[mode + "/" + arm] = dict(**evidence, digest=digest(result.encode()))
    print(json.dumps(dict(virtual=True, runtime=rt, controls=len(checks), rows=rows,
                          executable=digest(exe.read_bytes()), reference=trusted_sha), sort_keys=True))


if __name__ == "__main__":
    check(Path(sys.argv[1]).resolve(), sys.argv[2], Path(sys.argv[3]), sys.argv[4])
