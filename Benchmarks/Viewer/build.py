"""Bundle the offline trace viewer and optional local evidence. Standard library only."""
import argparse
import json
from pathlib import Path

HERE = Path(__file__).resolve().parent
LIMIT = 16 * 1024 * 1024


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("traces", nargs="*", type=Path, metavar="TRACE.json")
    parser.add_argument("-o", "--output", type=Path, default=Path("tmp/viewer.html"))
    args = parser.parse_args()
    if args.output.suffix.lower() != ".html":
        parser.error("choose an .html output")
    traces = []
    for path in args.traces:
        if path.stat().st_size > LIMIT:
            parser.error(f"{path.name} exceeds the 16 MiB limit")
        data = json.loads(path.read_text(encoding="utf-8-sig"))
        traces.append({"file": path.name, "data": data})
    # JSON appears inside a script data block, where an HTML end tag must be escaped.
    payload = json.dumps(traces, allow_nan=False, separators=(",", ":")).replace("<", r"\u003c")
    page = (HERE / "viewer.html").read_text(encoding="utf-8")
    for name in ("style.css", "model.js", "viewer.js"):
        page = page.replace("{{" + name + "}}", (HERE / name).read_text(encoding="utf-8"))
    page = page.replace("{{evidence}}", payload)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(page, encoding="utf-8")
    print(f"Built {args.output} with {len(traces)} embedded trace(s)")


if __name__ == "__main__":
    main()
