# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Measure fixture output without saving its text. The terminal owns stdin."""
from hashlib import sha256
import json
import os
from pathlib import Path
import subprocess
import sys


def main():
    dotnet, runner, *options, document, source = sys.argv[1:]
    folder = Path(os.environ["GIVE_BOX"])
    assert Path(runner).name == "RecordRunner.dll" and source == "-"
    assert options == ["--observe-activations"]
    plan = Path(document)
    assert plan.stat().st_mode & 0o777 == 0o600
    (folder / "actual-plan").write_text(sha256(plan.read_bytes()).hexdigest())
    out = sha256()
    with subprocess.Popen([dotnet, runner, *options, document, source], stdout=subprocess.PIPE, pass_fds=(3,)) as child:
        while data := os.read(child.stdout.fileno(), 4096):
            sys.stdout.buffer.write(data)
            sys.stdout.buffer.flush()
            out.update(data)
            (folder / "console-out").write_text(out.hexdigest())
        status = child.wait()
    (folder / "console-exit").write_text(json.dumps(dict(status=status, path=document)))
    return status


if __name__ == "__main__":
    sys.exit(main())
