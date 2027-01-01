# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build an offline timeline for a single measured traversal or range enumeration."""
import argparse
import json
from pathlib import Path

from build import require, unique

FIELDS = {"Kind", "Ordinal", "Offset", "Length", "Count", "Bytes", "StartNs", "EndNs", "Thread"}


def validate(trace):
    require(isinstance(trace, dict) and set(trace) == {"Schema", "Events", "Truncated"} and
            trace["Schema"] == "monad.traversal.v1" and type(trace["Truncated"]) is bool, "Unknown capture")
    events = trace["Events"]
    require(isinstance(events, list) and len(events) <= 65536, "Invalid event count")
    seen = set()
    for e in events:
        require(isinstance(e, dict) and set(e) == FIELDS and e["Kind"] in ("subtree", "lease", "index", "stream"),
                "Unexpected event")
        for k in FIELDS - {"Kind"}:
            require(type(e[k]) is int and (-1 if k == "Offset" else 0) <= e[k] < 2**53, "Invalid integer")
        require(e["Thread"] > 0 and e["StartNs"] <= e["EndNs"], "Invalid interval")
        n = e["Ordinal"]
        require((e["Kind"], n) not in seen, "Repeated event")
        seen.add((e["Kind"], n))
        if e["Kind"] == "subtree":
            require((n == 0 and e["Offset"] == -1 and e["Length"] == 0) or
                    (0 <= e["Offset"] < n and e["Length"] > 0), "Invalid parent")
        else:
            require(e["Offset"] >= 0 and e["Length"] > 0, "Invalid byte range")
    if any(k == "subtree" for k, _ in seen):
        require(all(k == "subtree" for k, _ in seen), "Mixed captures")
        if not trace["Truncated"]:
            require(all(("subtree", e["Offset"]) in seen for e in events if e["Ordinal"]),
                    "Absent parent")
            require(("subtree", 0) in seen, "Missing root")
    return trace


def build(path):
    require(path.stat().st_size <= 20 << 20, "Capture too large")
    data = json.loads(path.read_bytes(), object_pairs_hook=unique)
    require(isinstance(data, dict), "Expected object")
    trace = validate(data.get("trace", data))
    template = Path(__file__).with_suffix(".html").read_text(encoding="utf8")
    return template.replace("{{capture}}", json.dumps(trace, separators=(",", ":")))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("capture", type=Path)
    parser.add_argument("-o", type=Path, required=True)
    args = parser.parse_args()
    try:
        require(args.o.resolve() != args.capture.resolve(), "Choose a separate output")
        args.o.write_text(build(args.capture), encoding="utf8")
    except (OSError, ValueError, RecursionError) as error:
        parser.error(str(error))
