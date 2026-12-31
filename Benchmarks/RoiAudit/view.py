"""Build a self-contained comparison page after independently checking the report."""
import argparse
import json
from pathlib import Path

from audit import audit, sha, unique


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("report", type=Path)
    parser.add_argument("--inputs", type=Path, default=Path("tmp/dedup-reference/inputs"))
    parser.add_argument("-o", "--output", type=Path, required=True)
    args = parser.parse_args()
    raw = args.report.read_bytes()
    doc = json.loads(raw, object_pairs_hook=unique)
    json.dumps(doc, allow_nan=False)
    checked = audit(doc, args.inputs)
    for run, data in zip(checked["runs"], doc["runs"]):
        for variant, summary in run["variants"].items():
            rows = [r for r in data["rows"] if r["block"] >= 0 and r["variant"] == variant]
            for key in ("wall", "cpu", "process"):
                samples = [r[key + "_ns"] for r in rows]
                summary[key] = samples
    checked["sha256"] = sha(raw)
    page = Path(__file__).with_name("view.html").read_text(encoding="utf-8")
    payload = json.dumps(checked, allow_nan=False).replace("<", r"\u003c")
    if args.report.resolve() == args.output.resolve():
        parser.error("Choose a separate output file")
    args.output.write_text(page.replace("/*DATA*/", payload), encoding="utf-8")


if __name__ == "__main__":
    main()
