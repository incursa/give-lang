# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check the published receipt, reply loss and exclusion across independent processes."""
from concurrent.futures import ThreadPoolExecutor
import json
from pathlib import Path
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
EXE = HERE / "bin/Release/net10.0/PlatformStudy.dll"


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def check(folder):
    def send(batch):
        result = subprocess.run(["dotnet", EXE, "receipts", folder], cwd=ROOT, input=batch, capture_output=True, timeout=30)
        require(not result.returncode and not result.stderr, (result.returncode, result.stderr))
        return [json.loads(line) for line in result.stdout.splitlines()]

    requests = (HERE / "requests.jsonl").read_bytes()
    answers = send(requests)
    require([r["sequence"] for r in answers] == [1, 2, 3, 4, 5, 5, 6], answers)
    require([r["decision"]["accepted"] for r in answers] == [True, True, True, False, True, True, False], answers)
    require(send(requests) == answers, "fresh process returned different receipts")
    malformed = b'{"id":"missing"}\n' + requests.splitlines()[4].replace(b"report-42", b"changed")
    require(send(malformed) == [{"failure": "JsonException"}, {"failure": "ReusedRequestException"}],
            "unexpected request reuse or malformed input handling")
    def race(i):
        # Each process sees the same log with its own in-memory scopes.
        return send(b"\n".join(json.dumps(dict(key="race", id=f"{i}-{j}", command="Start",
                                            expectedVersion=0, expectedAttempt=0)).encode() for j in range(16)))

    with ThreadPoolExecutor(max_workers=4) as workers:
        starts = [r for group in workers.map(race, range(4)) for r in group]
        require(len(starts) == 64 and sorted(r["sequence"] for r in starts) == list(range(1, 65)), ("receipt order", [(r["sequence"],r["id"],r["decision"]["accepted"]) for r in starts]))
        require(sum(r["decision"]["accepted"] for r in starts) == 1, "conditional publication race")
        finish = json.dumps(dict(key="race", id="publish", command="Finish", expectedVersion=1,
                                 expectedAttempt=1, output="done")).encode()
        replies = list(workers.map(send, [finish] * 4))
        require(replies.count(replies[0]) == 4 and replies[0][0]["sequence"] == 65, "finish reply changed")
    files = list(folder.glob("*/*.json"))
    commits = [json.loads(f.read_bytes()) for f in files]
    require(len(files) == 71 and not list(folder.glob("*/*.pending")), "receipt count or incomplete commit")
    require(sorted(r["input"]["output"] for r in commits if r["decision"]["publish"]) ==
            ["done", "report-42"], "unexpected publication")
    print("PASS fresh process replay, four writers, 64 unique starts, one winner, four matching finish replies")


if __name__ == "__main__":
    compiler = ROOT / "give"
    plan = subprocess.check_output([compiler, "plan", HERE / "Fenced.gv"], cwd=ROOT, timeout=90)
    subprocess.run(["node", HERE / "fenced.cjs"], input=plan, cwd=ROOT, check=True, timeout=30)
    (ROOT / "tmp").mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ROOT / "tmp") as folder:
        check(Path(folder))
