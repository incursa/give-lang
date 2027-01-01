# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare two isolated literal encodings. Only the build command needs .NET."""
from argparse import ArgumentParser
import json
from pathlib import Path
import subprocess
import sys

from model import compact, decode, listing, parse, read, require, run, validate

HERE = Path(__file__).resolve().parent
TOOL = HERE / "bin/Release/net10.0/StringConstants.dll"
MODES = {".gli": "inline", ".glp": "pool"}


def build_adapter():
    subprocess.run(["dotnet", "build", HERE, "-c", "Release", "-m:2", "-v:q", "-p:NuGetAudit=false"],
                   stdout=sys.stderr, check=True, timeout=120)


def compile_source(path, inputs=()):
    proc = subprocess.run(["dotnet", TOOL, path, *map(str, inputs)], capture_output=True, timeout=120)
    if proc.returncode:
        raise ValueError(proc.stderr.decode().strip())
    info = json.loads(proc.stdout)
    program = validate(info["program"])
    for row in info.get("observations", []):
        require(run(program, row["input"]) == row, f"Trial and Give controls disagree for {row['input']}")
    return info


def encoded(program, suffix):
    require(suffix in (*MODES, ".glt"), "Use .glt for a listing, .gli for inline or .glp for a pool")
    if suffix == ".glt":
        data = listing(program)
        restored = parse(data)
    else:
        mode = MODES[suffix]
        data = compact(program, mode)
        restored = decode(data, mode)
    require(program == restored, "Representation changed the validated model")
    return data


def describe(info):
    sites = [dict(site, expanded=3 * site["scalars"] - 1 if site["scalars"] else 3) for site in info["sites"]]
    steps = info["program"]["steps"]
    old = sum(s["expanded"] for s in sites)
    base = len(steps) - len(sites)
    return dict(sourceBytes=info["sourceBytes"], sites=sites, otherSlots=base,
                payloadBytes=sum(site["payloadBytes"] for site in sites),
                expandedSlots=base + old, trialSlots=len(steps), diagnostics=info["diagnostics"],
                previewSlots=info.get("previewSlots"))


def explain(name, summary):
    lines = [f"{name} · {len(summary['sites'])} strings, {summary['payloadBytes']} payload bytes, "
             f"{summary['expandedSlots']} expanded slots, {summary['trialSlots']} trial slots"]
    for issue in summary["diagnostics"]:
        lines.append(f"Legacy expansion at {issue['line']+1}:{issue['column']+1} · {issue['code']} {issue['message']}")
        if issue["code"] == "MS5111" and summary["sites"]:
            largest = max(summary["sites"], key=lambda site: site["expanded"])
            lines.append(f"The largest string at {largest['line']+1}:{largest['column']+1} has "
                         f"{largest['scalars']} scalars and expands to {largest['expanded']} slots.")
            total = summary["expandedSlots"] - summary["otherSlots"]
            lines.append(f"All strings together account for {total} slots. Other work needs "
                         f"{summary['otherSlots']}. The preview body limit is 256.")
    return "\n".join(lines)


def main():
    cli = ArgumentParser(description=__doc__)
    actions = cli.add_subparsers(dest="action", required=True)
    build = actions.add_parser("build", help="bind a single console main(int), save three forms and a source map")
    build.add_argument("source", type=Path)
    build.add_argument("directory", type=Path)
    convert = actions.add_parser("convert", help="convert a .glt, .gli or .glp to a fresh path")
    convert.add_argument("input", type=Path)
    convert.add_argument("output", type=Path)
    execute = actions.add_parser("run", help="run a model with one or more signed i32 arguments")
    execute.add_argument("input", type=Path)
    execute.add_argument("values", nargs="+", type=int)
    args = cli.parse_args()
    if args.action == "build":
        build_adapter()
        info = compile_source(args.source)
        summary = describe(info)
        artifacts = {ext: encoded(info["program"], ext) for ext in (".glt", *MODES)}
        summary["artifactBytes"] = {ext: len(data) for ext, data in artifacts.items()}
        args.directory.mkdir(parents=True)
        for ext, data in artifacts.items():
            with (args.directory / (args.source.stem + ext)).open("xb") as out:
                out.write(data)
        with (args.directory / "sites.json").open("x", encoding="utf-8") as out:
            print(json.dumps(summary, indent=2), file=out)
        print(explain(args.source.name, summary))
    elif args.action == "convert":
        data = encoded(read(args.input), args.output.suffix)
        with args.output.open("xb") as out:
            out.write(data)
    else:
        program = read(args.input)
        for value in args.values:
            print(json.dumps(run(program, value), ensure_ascii=False))


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError, subprocess.SubprocessError) as error:
        sys.exit(f"literal lab · {error}")
