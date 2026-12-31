"""Offline structure, coverage and scoring checks for candidates.json."""
import argparse
from datetime import date
import json
from pathlib import Path
import re
from urllib.parse import urlsplit

REGISTER = Path(__file__).with_name("candidates.json")
CATEGORIES = {"image processing", "video", "build systems", "etl", "search",
              "ray tracing", "scientific", "analytics", "financial"}
LIMITS = {"source": 4, "scheduler": 3, "access": 3, "oracle": 3}
TEXT = {"id", "project", "category", "license", "license_url", "dataset", "A", "B",
        "host", "scheduler", "control", "oracle", "gap", "status"}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def unique(pairs):
    result = dict(pairs)
    require(len(pairs) == len(result), "duplicate JSON key")
    return result


def check_url(url):
    require(isinstance(url, str) and not re.search(r"\s", url), "invalid URL")
    parsed = urlsplit(url)
    require(parsed.scheme == "https" and parsed.hostname and "." in parsed.hostname
            and parsed.username is None and parsed.path, f"invalid source {url}")


def validate(doc):
    require(isinstance(doc, dict) and set(doc) == {"schema", "reviewed", "dataset_policy", "candidates"},
            "unexpected register fields")
    require(doc["schema"] == "discovery.candidates.v1", "unknown schema")
    require(doc["dataset_policy"] == "generated-only", "unexpected input policy")
    date.fromisoformat(doc["reviewed"])
    rows = doc["candidates"]
    require(isinstance(rows, list) and rows, "no candidates")
    ids, categories, order = set(), set(), []
    for rank, row in enumerate(rows, 1):
        require(isinstance(row, dict) and set(row) == TEXT | {"rank", "score", "references"},
                f"row {rank} fields")
        require(type(row["rank"]) is int and row["rank"] == rank, f"expected rank {rank}")
        for key in TEXT:
            require(isinstance(row[key], str) and row[key].strip(), f"row {rank} empty {key}")
        name = row["id"]
        require(re.fullmatch("[a-z0-9]+(-[a-z0-9]+)*", name) and name not in ids, f"invalid id {name}")
        ids.add(name)
        categories.add(row["category"])
        require(row["status"] in {"reference", "proposal"}, f"{name} status")
        refs = row["references"]
        require(isinstance(refs, list) and refs, f"{name} needs upstream references")
        for url in [row["license_url"], *refs]:
            check_url(url)
        require(len(set(refs)) == len(refs), f"{name} duplicate source")
        score = row["score"]
        require(isinstance(score, dict) and score.keys() == LIMITS.keys(), f"{name} rubric")
        for key, value in score.items():
            require(type(value) is int and 1 <= value <= LIMITS[key], f"{name} {key} score")
        order.append((-sum(score.values()), -score["source"], -score["scheduler"], name))
    require(categories == CATEGORIES, f"category mismatch {categories ^ CATEGORIES}")
    require(order == sorted(order), "rows disagree with score order")
    require([row["id"] for row in rows if row["status"] == "reference"] == ["ffmpeg-blackframe"],
            "reference must match the implemented case")
    return rows


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("path", nargs="?", type=Path, default=REGISTER)
    args = parser.parse_args()
    try:
        rows = validate(json.loads(args.path.read_text(encoding="utf-8"), object_pairs_hook=unique))
    except (TypeError, ValueError, OSError) as exc:
        parser.error(str(exc))
    for row in rows:
        print(row["rank"], row["id"], sum(row["score"].values()), row["status"])
    print(f"PASS {len(rows)} candidates across {len(CATEGORIES)} categories")


if __name__ == "__main__":
    main()
