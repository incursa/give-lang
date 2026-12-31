"""Compact, independently checked process rows. Keep different capture protocols explicit."""
import json
import re
from pathlib import Path

import history

DEFAULT = sorted((Path(__file__).resolve().parent / "more").glob("*.json"))
LABELS = {
    "ripgrep-exists": ("ripgrep", "Marker", {"first": "first block", "last": "last block", "missing": "absent"}),
    "duckdb-rollup": ("DuckDB", "Revenue", {"four-partitions": "4 partitions", "empty-partition": "1 of 4 empty"}),
    "Dense": ("Dense", "Arithmetic", {"dense-65536": "65,536 records"}),
    "UTS": ("UTS", "Tree", {"T1": "T1", "T3": "T3"}),
    "fclones": ("fclones", "SHA-256", {"small": "small", "mixed": "mixed", "medium": "medium"}),
}


def load(paths, revision, cpu, sample):
    result = {}
    for path in paths:
        doc = json.loads(path.read_bytes(), object_pairs_hook=history.unique)
        history.require(doc["schema"] == "give.more.v1" and doc["cpu"] == cpu and
                        revision == doc["revision"] and re.fullmatch("[0-9a-f]{40}", revision)
                        and doc["rows"], "Incompatible suite or empty evidence")
        for item in doc["rows"]:
            family, case = item["family"], item["case"]
            history.require(family in LABELS and case in LABELS[family][2] and
                            item["clock"] == "Process" and type(item["workers"]) is int and
                            item["workers"] == 1 and isinstance(item["work"], dict) and item["work"]
                            and all(isinstance(item[k], str) and item[k] for k in ("note", "reference")),
                            "Unknown workload or measurement boundary")
            history.digest(item["input_sha256"])
            history.require((family, case) not in result, "Duplicate process row")
            for key in ("ref", "jit", "aot"):
                xs = item[key]
                history.require(isinstance(xs, list) and len(xs) == 9, "Expected nine measured processes")
                sample(xs)
            result[family, case] = item
    return result
