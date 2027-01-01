# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Optional cross-check of logical action events and bytes with the Ninja workload's oracle."""

import json
from pathlib import Path
import runpy
import sys


def replay(history, oracle):
    before = {}
    for case, row in zip(oracle["SCENARIOS"], history, strict=True):
        if case.name != row["name"]:
            raise ValueError(f"Expected scenario {case.name}")
        # No file identity in this model. Only compare the bytes in each snapshot.
        after = {name: (value.encode("ascii"),) for name, value in row["outputs"].items()}
        failed = row["result"] is None
        oracle["verify"](case, 1, int(failed), row["events"], before, after)
        if not failed and row["result"] != row["outputs"]["total"]:
            raise ValueError(f"{case.name} incorrect current result")
        before = after
    print(f"PASS {len(history)} scenarios of action events and output bytes")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit("Expected EVIDENCE.json and Benchmarks/Ninja/oracle.py")
    replay(json.loads(Path(sys.argv[1]).read_bytes())["history"], runpy.run_path(sys.argv[2]))
