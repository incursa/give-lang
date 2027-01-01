# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build the Give frontend from source and from pins, then run the differential oracle."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
LIBRARY = ROOT / "Experiments/Library"
BIN = LIBRARY / "bin/Release/net10.0"
STACK = ROOT / "examples/collections/Stack.gv"
POSITIONS = ROOT / "Experiments/TypesBcl/ScalarText/Positions.gv"
STAGES = ["Lexer", "Assemble", "Parser"]


def check_refusals(work, give, modules):
    # These clients use the same pins as the frontend. A string in a kind
    # field or an incomplete consumer must fail at the offending expression.
    source = work / "Invalid.gv"
    client = """namespace Invalid;
import Frontend.Lexer;
import Frontend.Assemble;
import Frontend.Parser;

public int main(string s) {
    var stream = Tokens(s);
    var row = stream.tokens[0];
    var edit = Token(KIND,row.text,row.start,row.width,row.leading,row.fragment);
    var next = Stream(ReplaceAt(stream.tokens,0,edit),stream.diagnostics);
    return Parse(next) switch {
        ARMS
    };
}
"""
    for kind, arms, reason in [
            ('"Identifier"', "Tree(nodes) => Count(nodes), Error(issue) => issue.start", "MS5108: Expected Kind field"),
            ("Kind.Identifier()", "Error(issue) => issue.start", "GV2136: Switch on 'ParseResult' is missing Tree")]:
        source.write_text(client.replace("KIND", kind).replace("ARMS", arms), encoding="utf-8")
        try:
            give("package", "--entry", "Invalid.main", *modules, source, stderr=subprocess.PIPE)
        except subprocess.CalledProcessError as exc:
            if reason not in exc.stderr.decode("utf-8", errors="replace"):
                raise ValueError(f"Expected {reason}, got {exc.stderr!r}") from exc
        else:
            raise ValueError(f"Expected rejection: {reason}")
    print("Raw token kind and incomplete parse result switch rejected", flush=True)


def check(work, build, heap_mib=None):
    env = dict(os.environ, TMPDIR=str(work), TMP=str(work), TEMP=str(work))
    env.setdefault("DOTNET_PROCESSOR_COUNT", "2")
    if build:
        subprocess.run(["dotnet", "build", LIBRARY, "-c", "Release", "-m:1", "-nr:false",
                        "-p:NuGetAudit=false", "-p:UseSharedCompilation=false"],
                       check=True, cwd=ROOT, env=env)

    def give(*args, stderr=None):
        return subprocess.check_output(["dotnet", BIN / "Monad.Library.dll", *args],
                                       cwd=HERE, env=env, stderr=stderr)

    def pin(name, path, *dependencies):
        data = give("pack", *dependencies, name, path)
        module = work / (name + ".json")
        module.write_bytes(data)
        return ["--module", module, hashlib.sha256(data).hexdigest()]

    sources = [STACK, POSITIONS, *(HERE / (stage + ".gv") for stage in STAGES), HERE / "Frontend.gv"]
    for source in sources:
        if re.search(r"for\s*\(\s*(?:var|int)\s+(\w+)\s*=\s*0\s*;\s*\1\s*<\s*1\s*;",
                     source.read_text(encoding="utf-8")):
            raise ValueError(f"Unexpected one-pass loop in {source}")
    entries = ["--entry", "Frontend.Lex", "--entry", "Frontend.main"]
    direct = give("package", *entries, *sources)
    stack = pin("Give.Stacks", STACK)
    common = stack + pin("Give.Text", POSITIONS)
    # Assembly and parsing both import the lexical record family. The
    # parser can consume a constructed stream without the assembler.
    lexical = common + pin("Frontend.Lexer", "Lexer.gv", *common)
    modules = lexical + pin("Frontend.Assemble", "Assemble.gv", *lexical)
    modules += pin("Frontend.Parser", "Parser.gv", *lexical)
    packed = give("package", *entries, *modules, "Frontend.gv")
    if direct != packed:
        raise ValueError("Separately packed stages changed the frontend package")
    # Both scans, including a deferred rescan, must pass typed events to
    # assembly. The only text conversion on the parse path is the final report.
    bodies = {entry["name"]: entry["plan"] for body in json.loads(packed)["bodies"] for entry in body["exports"]}

    def activities(plan, name):
        return [step["activity"] for step in bodies[plan]["steps"] if step["activity"]["name"] == name]

    def typed_edge(caller, producer, consumer, argument, result, owner):
        outputs = activities(caller, "call." + producer)
        inputs = activities(caller, "call." + consumer)
        port = activities(consumer, "Parameter")[argument]["type"]
        if (not outputs or len(outputs) != len(inputs) or
                not port.startswith("record." + result + ".") or not port.endswith("@unit." + owner) or
                any(output["type"] != port for output in outputs) or
                sorted(item["inputs"][argument] for item in inputs) != sorted(item["id"] for item in outputs)):
            raise ValueError(f"Expected a direct {result} edge from {producer} to {consumer}")

    typed_edge("Frontend.Assemble.Tokens", "Frontend.Lexer.Scan", "Frontend.Assemble.Assemble",
               1, "Array_Lexeme", "Frontend.Lexer")
    typed_edge("Frontend.main", "Frontend.Assemble.Tokens", "Frontend.Parser.Parse",
               0, "Stream", "Frontend.Lexer")
    typed_edge("Frontend.main", "Frontend.Parser.Parse", "Frontend.Render",
               0, "ParseResult", "Frontend.Parser")
    maximum = max(len(plan["steps"]) for plan in bodies.values())
    if maximum > 256:
        raise ValueError("Plan capacity exceeded")
    print(f"Source and five pins match across {len(bodies)} plans, largest {maximum} activities", flush=True)
    check_refusals(work, give, modules)

    frontend = work / "frontend.json"
    frontend.write_bytes(packed)
    probe = work / "probe.json"
    probe.write_bytes(give("package", "--entry", "FrameChecks.Probe", "--entry", "FrameChecks.Position",
                           "--entry", "TokenChecks.Spans", "--entry", "TokenChecks.Replace",
                           *modules, "Frontend.gv", "StackChecks.gv", "TokenChecks.gv"))
    references = [f"--reference:{BIN / ('Monad.' + name + '.dll')}"
                  for name in ("Computation", "MapExecution", "Compiler")]
    # Prefer earlier collection between files when loading large source trees.
    env.setdefault("DOTNET_GCConserveMemory", "5")
    options = []
    if heap_mib is not None:
        limit = heap_mib * 1024 * 1024
        env["DOTNET_GCHeapHardLimit"] = format(limit, "x")
        options = [str(limit)]
    subprocess.run(["dotnet", "fsi", "--nologo", "--quiet", *references,
                    HERE / "Check.fsx", ROOT, frontend, probe, *options], cwd=HERE, env=env, check=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--no-build", action="store_true", help="Reuse a current Release build of Library")
    parser.add_argument("--heap-mib", type=int, help="Verify a managed heap limit on the F# comparison process")
    args = parser.parse_args()
    if args.heap_mib is not None and not 0 < args.heap_mib < 1 << 43:
        parser.error("--heap-mib must give a positive limit that fits in a signed 64-bit byte count")
    with tempfile.TemporaryDirectory(prefix="give-frontend-") as folder:
        check(Path(folder), not args.no_build, args.heap_mib)
