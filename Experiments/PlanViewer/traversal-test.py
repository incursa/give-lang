# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Validate complete and partial traversal captures from the two sample applications."""
from copy import deepcopy
import json
import sys
from pathlib import Path
from traversal import build, validate

search, log = map(Path, sys.argv[1:])
report = json.loads(search.read_bytes())
tree = validate(report["trace"])
ranges = validate(json.loads(log.read_bytes()))


def require(ok):
    if not ok:
        raise ValueError("Unexpected traversal evidence")


def reject(event, key, value):
    bad = deepcopy(event)
    bad["Events"][0][key] = value
    try:
        validate(bad)
    except ValueError:
        return
    raise ValueError(f"Accepted bad {key}")


require(not tree["Truncated"] and not ranges["Truncated"])
require(sum(e["Count"] for e in tree["Events"]) == report["candidates"])
require(sum(e["Count"] for e in ranges["Events"] if e["Kind"] != "lease") == 150000)
require(all("{{capture}}" not in build(p) for p in (search, log)))
for trace in (tree, ranges):
    reject(trace, "Kind", "</script>")
    reject(trace, "Thread", True)
    reject(trace, "Bytes", -1)
    reject(trace, "StartNs", 2**54)
    reject(trace, "Ordinal", -1)
    reject(trace, "Extra", 42)
partial = dict(tree, Truncated=True, Events=tree["Events"][-1:])
validate(partial)
print("PASS complete and truncated captures, work counts, 12 rejected mutations")
