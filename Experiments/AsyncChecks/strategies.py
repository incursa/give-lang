# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Bounded checks that the direct pair path keeps its admission boundary."""
import json
import sys

with open(sys.argv[1], encoding="utf-8") as source:
    exports = {item["name"]: item["cil"]["strategy"] for item in json.load(source)["exports"]}

for name in ("SeparateInputs", "ReversedSlots"):
    if exports[name] != "async-independent":
        raise AssertionError((name, exports[name]))
for name in ("GuardedPair", "SerialPair", "ExtraRoot", "SharedRead"):
    if exports[name] == "async-independent":
        raise AssertionError((name, exports[name]))
print("PASS independent read shape admission")
