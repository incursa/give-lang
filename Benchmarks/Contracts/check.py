#!/usr/bin/env python3
"""Exercise behavioral substitution and project two freshly built CIL contracts."""
import argparse
import asyncio
from dataclasses import asdict, replace
import json
from pathlib import Path
import subprocess
import tempfile

from contract import Binding, Identity, Method, Requirement, Value, check, conflict, from_export
from stream import STREAM, exercise

ROOT = Path(__file__).resolve().parents[2]
PILOTS = ROOT / "Experiments"
CURSOR = Requirement((
    Method("AdvanceLeft", ("int",), "int", "ordered", "ordered", "pair", ("left",), "exclusive"),
    Method("AdvanceRight", ("int",), "int", "ordered", "ordered", "pair", ("right",), "exclusive"),
    Method("Snapshot", ("text", "text"), "text", "ordered", "ordered", "pair",
           ("left", "right"), "exclusive"),
))
DIALOGUE = Requirement((
    Method("WriteLine", ("text",), "int", "ordered", "ordered", "terminal", (), "invocation"),
    Method("ReadLine", ("text",), "text", "ordered", "ordered", "terminal", (), "invocation"),
    Method("Greeting", ("text",), "text", "read", "deferred"),
))


def witness(methods):
    """Supply host evidence separately. Never infer these promises from a signature."""
    scopes = {}
    bindings = []
    for method in methods:
        scope = scopes.setdefault(method.receiver, Identity(method.receiver)) if method.receiver else None
        bindings.append(Binding(method, scope, "joined", "propagate"))
    return Value(tuple(bindings))


def edit(value, name, **changes):
    bindings = []
    for binding in value.bindings:
        if binding.method.name == name:
            method = replace(binding.method, **changes.get("method", {}))
            binding = replace(binding, method=method, **changes.get("binding", {}))
        bindings.append(binding)
    return replace(value, bindings=tuple(bindings))


def build(cli, work, path, export):
    destination = work / export
    subprocess.run(["dotnet", cli, "build", path, destination], check=True,
                   stdout=subprocess.DEVNULL, timeout=60)
    api = json.loads((destination / "api.json").read_text(encoding="utf-8"))
    return from_export(api, export)


def verify(cursor, dialogue, candidate):
    trials = []

    def expect(name, req, value, *expected):
        issues = check(req, value)
        actual = {issue.code for issue in issues}
        if actual != set(expected):
            raise AssertionError(f"{name}: expected {expected}, got {issues}")
        trials.append(dict(case=name, compatible=not issues, reasons=[asdict(i) for i in issues]))

    pair = witness(cursor)
    terminal = witness(dialogue)
    expect("cursor", CURSOR, pair)
    expect("console", DIALOGUE, terminal)
    expect("metadata alone", CURSOR, Value(tuple(Binding(m) for m in cursor)),
           "cleanup", "failure", "identity")
    expect("project extra members", Requirement(CURSOR.methods[:1]), pair)
    expect("missing field", CURSOR, Value(pair.bindings[:-1]), "member")
    expect("wrong input", CURSOR, edit(pair, "AdvanceLeft", method=dict(inputs=("text",))), "inputs")
    expect("split scope with identical label", CURSOR,
           edit(pair, "Snapshot", binding=dict(scope=Identity("pair"))), "split")
    expect("split symbol", CURSOR, edit(pair, "Snapshot", method=dict(receiver="other")), "split")
    expect("renamed receiver", CURSOR, witness(tuple(replace(m, receiver="renamed") for m in cursor)))
    independent = replace(CURSOR.methods[0], name="MoveOther", receiver="other")
    two = replace(CURSOR, methods=(*CURSOR.methods, independent))
    separate = witness(two.methods)
    expect("independent receivers", two, separate)
    expect("hidden alias", two, edit(separate, "MoveOther", binding=dict(scope=separate.bindings[0].scope)),
           "alias")
    expect("group order", CURSOR, edit(pair, "Snapshot", method=dict(groups=("right", "left"))))
    expect("weaker claim", CURSOR, edit(pair, "Snapshot", method=dict(groups=("left",))), "groups")
    expect("undeclared conflict", CURSOR, edit(pair, "AdvanceLeft", method=dict(groups=("left", "right"))),
           "groups")
    shared = edit(pair, "Snapshot", method=dict(access="shared"))
    expect("shared reader cannot promise exclusion", CURSOR, shared, "access")
    reads = replace(CURSOR, methods=(*CURSOR.methods[:2], replace(CURSOR.methods[2], access="shared")))
    expect("shared reader", reads, shared)
    expect("hidden serialization", reads, pair, "access")
    left, right, snapshot = pair.bindings
    shared_snapshot = shared.bindings[-1]
    # Same-label scopes of separate instances never conflict. Shared readers
    # conflict with overlapping writers, but two readers need no exclusion.
    conflicts = [conflict(left, right), conflict(left, snapshot), conflict(right, snapshot),
                 conflict(snapshot, snapshot), conflict(shared_snapshot, shared_snapshot),
                 conflict(left, shared_snapshot), conflict(shared_snapshot, right),
                 conflict(left, separate.bindings[0]), conflict(*terminal.bindings[:2])]
    if conflicts != [False, True, True, True, False, True, True, False, False]:
        raise AssertionError(("Cross-invocation conflicts", conflicts))
    expect("deferred prompt", DIALOGUE, edit(terminal, "WriteLine", method=dict(demand="deferred")), "demand")
    expect("eager lookup", DIALOGUE, edit(terminal, "Greeting", method=dict(demand="eager")), "demand")
    expect("effectful conversion", Requirement((Method("Greeting", ("text",), "text", "pure", "deferred"),)),
           terminal, "effect")
    lookup = Method("ReadLine", ("text",), "text", "read", "deferred")
    expect("consuming read cannot be dropped", Requirement((lookup,)), terminal, "effect", "demand", "access")
    conversation = replace(DIALOGUE, session=True)
    expect("single method versus session", conversation, terminal, "session")
    expect("host owns entire session", conversation, replace(terminal, session=True))

    fingerprint, = candidate
    raw = Method("Fingerprint", ("int",), "bytes", "read", "deferred")
    expect("ordinary fingerprint", Requirement((raw,)), witness((fingerprint,)))
    probe = replace(raw, receiver="file", access="shared", groups=("content",),
                    promises=frozenset({"cancelSafe"}))
    guarded = Requirement((probe,))
    expect("read alone lacks access and cancellation evidence", guarded, witness(candidate),
           "access", "groups", "identity", "promises")
    host = replace(fingerprint, receiver="file", access="shared", groups=("content",))
    expect("shared claim alone", guarded, witness((host,)), "promises")
    expect("shared cancelable read", guarded, witness((replace(host, promises=probe.promises),)))
    update = Requirement((replace(CURSOR.methods[0], promises=frozenset({"wholeUpdate"})),))
    expect("a series of protected calls cannot promise one update", update, pair, "promises")
    commit = Method("Commit", ("record",), "unit", "ordered", "ordered", "sink",
                    ("output",), "exclusive", frozenset({"ordinal", "scoped"}))
    expect("arrival order can choose the wrong owner", Requirement((commit,)),
           witness((replace(commit, promises=frozenset({"scoped"})),)), "promises")
    expect("ordinal sink", Requirement((commit,)), witness((commit,)))

    stream = replace(witness(STREAM.methods), session=True)
    expect("stream shape", replace(STREAM, interface=None), stream)
    expect("nominal opt-in", STREAM, stream, "interface")
    expect("lookalike name", STREAM, replace(stream, interfaces=(Identity("PullStream"),)), "interface")
    declared = replace(stream, interfaces=(STREAM.interface,))
    expect("nominal and behavioral obligations", STREAM, declared)
    expect("early close", STREAM, edit(declared, "Close", binding=dict(cleanup="detached")), "cleanup")
    expect("escaping destination", STREAM, edit(declared, "Fill", method=dict(promises=frozenset())), "promises")
    expect("error becomes EOF", STREAM, edit(declared, "NextLength", binding=dict(failure="swallow")), "failure")
    expect("speculative pull", STREAM, edit(declared, "NextLength", method=dict(demand="eager")), "demand")
    expect("split cleanup", STREAM, edit(declared, "Close", binding=dict(scope=Identity("stream"))), "split")
    for invalid in (Value((*pair.bindings, pair.bindings[0])),
                    edit(pair, "Snapshot", method=dict(groups=("left", "left"))),
                    edit(pair, "Snapshot", method=dict(access="sometimes"))):
        try:
            check(CURSOR, invalid)
        except ValueError:
            continue
        raise AssertionError("Ambiguous provider admitted")
    return trials, conflicts


def stream_trial(dll):
    def run(*args):
        return json.loads(subprocess.check_output(
            ["dotnet", dll, "--count", "32", "--window", "3", "--bytes", "65536", *args], timeout=30))

    serial, parallel = run("--serial"), run("--workers", "2")
    for digest in ("decisionSha256", "payloadSha256"):
        if parallel[digest] != serial[digest]:
            raise AssertionError(f"Stream committed out of order: {digest}")
    stats = parallel["metrics"]
    if ([stats[k] for k in ("admitted", "committed", "hashes", "compressions", "skipped",
                            "active", "outstandingBytes")] != [32, 32, 32, 24, 8, 0, 0] or
            stats["peakItems"] > 3 or stats["peakBytes"] > 65536 or stats["peakWorkers"] > 2):
        raise AssertionError(stats)
    return dict(committed=stats["committed"], decision=parallel["decisionSha256"],
                payload=parallel["payloadSha256"])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--json", action="store_true")
    parser.add_argument("--library", type=Path, help="Use an existing Monad.Library.dll")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="behavior contracts ") as path:
        work = Path(path)
        feed = work / "feed"
        feed.mkdir()

        def compile_tool(project, name):
            target = work / project.name
            subprocess.run(["dotnet", "build", project, "-c", "Release",
                            "-m:1", "--artifacts-path", work / "obj", "-o", target,
                            f"-p:RestoreSources={feed}"], check=True, timeout=90, stdout=subprocess.DEVNULL)
            return target / name

        cli = args.library or compile_tool(PILOTS / "Library", "Monad.Library.dll")
        cursor = build(cli, work, PILOTS / "ResourcePilot/Rules/Cursors.msproj.json", "AdvanceBoth")
        dialogue = build(cli, work, PILOTS / "Dialogue/Rules/Dialogue.msproj.json", "Meet")
        candidate = build(cli, work, ROOT / "Benchmarks/Access/Access.msproj.json", "Candidate")
        observed = stream_trial(compile_tool(ROOT / "Benchmarks/Streaming", "Streaming.dll"))
    cases, conflicts = verify(cursor, dialogue, candidate)
    stream_cases = asyncio.run(asyncio.wait_for(exercise(), timeout=10))
    if args.json:
        print(json.dumps(dict(schema="benchmark.contracts.v1", cases=cases, streams=stream_cases,
                              conflictChecks=len(conflicts), streaming=observed), indent=2))
    else:
        accepted = sum(case["compatible"] for case in cases)
        print(f"PASS three CIL exports, {accepted} compatible views, {len(cases)-accepted} incompatible views, "
              f"3 malformed providers, {len(conflicts)} conflicts checked, {len(stream_cases)} gated streams")
        print(f"PASS serial and bounded C# stream matched {observed['committed']} commits, no outstanding credits")


if __name__ == "__main__":
    main()
