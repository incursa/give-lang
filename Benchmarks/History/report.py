"""Render one checked series as an offline, searchable table."""
import argparse
import json
from pathlib import Path

import history


def render(doc):
    history.validate(doc)
    page = Path(__file__).with_name("report.html").read_text(encoding="utf-8")
    data = json.dumps({k: doc[k] for k in ("source_revision", "host", "metrics")}, allow_nan=False)
    return page.replace("__SERIES__", data.replace("<", r"\u003c"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("input", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    page = render(history.read(args.input))
    with args.output.open("x", encoding="utf-8") as stream:
        stream.write(page)
