#!/usr/bin/env python3
"""Join live MonadSharp library previews to compiler-selected CPU strategies."""
import argparse
import hashlib
import json
from pathlib import Path
import platform
import subprocess
import sys
import tempfile
from time import perf_counter_ns

sys.dont_write_bytecode = True
from stdio import check, session

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
OUT = ROOT / "tmp/tooling"
ARTIFACTS = OUT / "artifacts"
SERVER = ARTIFACTS / "bin/Monad.LanguageServer/release/Monad.LanguageServer.dll"
LIBRARY = ARTIFACTS / "bin/Library/release/Monad.Library.dll"
ELIGIBLE = {
    "initial": {"Pair", "Wrapped"},
    "dependent": {"Wrapped"},
    "repaired": {"Pair", "Wrapped"},
    "effect-change": set(),
}


def dotnet(*args):
    process = subprocess.run(["dotnet", *args], cwd=ROOT, capture_output=True, timeout=180)
    if process.returncode:
        raise RuntimeError((process.stdout + process.stderr).decode(errors="replace"))
    return process.stdout


def build(path):
    dotnet("build", path, "-c", "Release", "-m:1", "--artifacts-path", ARTIFACTS)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def provenance():
    # The Round 19 integration overlay changes code generation without
    # changing the archived LSP implementation. Record actual inputs as well.
    sources = ["Monad.csproj", "Experiments/Library/Cil.cs", "Experiments/Library/Cil.Cpu.cs",
               "Experiments/Library/Program.cs", "Experiments/Runtime/CpuExecution.cs"]
    return {"fixtureBase": "9b6188d", "build": "adaptive CIL overlay",
            "sourceSha256": {name: sha((ROOT / name).read_bytes()) for name in sources}}


def snapshots():
    source = (HERE / "Pairs.msf").read_bytes().decode().replace("\r\n", "\n")
    manifest = (HERE / "Pairs.msproj.json").read_text()
    check("Mix(b, rounds)" in source, "Missing editable call")
    repaired = ("// repaired\n" + source).replace("\n", "\r\n")
    read = json.loads(manifest)
    read["clrImports"][0]["effect"] = "read"
    return [
        ("initial", source, manifest),
        ("incomplete", source.split("Mix(b, rounds)", 1)[0] + "Mix(b,", manifest),
        ("unbound", source.replace("Mix(b, rounds)", "Mix(unknown, rounds)", 1), manifest),
        ("dependent", source.replace("Mix(b, rounds)", "Mix(left, rounds)", 1), manifest),
        ("repaired", repaired, manifest),
        ("effect-change", repaired, json.dumps(read)),
    ]


def compile_snapshot(work, text, manifest):
    # Materialize the exact unsaved bytes in a fresh directory. Never reuse
    # an older build just because the export names or slot numbers still match.
    work.mkdir()
    project = work / "Pairs.msproj.json"
    project.write_bytes(manifest.encode())
    (work / "Pairs.msf").write_bytes(text.encode())
    output = work / "out"
    start = perf_counter_ns()
    dotnet(LIBRARY, "build", project, output)
    elapsed = perf_counter_ns() - start
    metadata = (output / "api.json").read_bytes()
    api = json.loads(metadata)
    for file, key in [("ToolingPairs.dll", "assemblySha256"), ("Monad.Runtime.dll", "runtimeSha256")]:
        check(sha((output / file).read_bytes()) == api[key].lower(), f"Stale {file}")
    return api, {"buildNs": elapsed, "apiSha256": sha(metadata), "dllSha256": api["assemblySha256"]}


def site(text, token, location):
    """Validate both endpoints. The CLI uses one-based lines and UTF-16 columns."""
    span = token["span"]
    start, end = span["start"], span["end"]
    encoded = text.encode("utf-16-le")
    check(0 <= start < end <= len(encoded) // 2 and end - start == span["length"], "Invalid span")
    for key, offset in [("start", start), ("end", end)]:
        before = encoded[:2 * offset].decode("utf-16-le").replace("\r\n", "\n").replace("\r", "\n")
        pos = {"line": before.count("\n"), "character": len(before.split("\n")[-1].encode("utf-16-le")) // 2}
        check(token["range"][key] == pos, "Position and span disagree")
    pos = token["range"]["start"]
    line, column = pos["line"] + 1, pos["character"] + 1
    check(location == {"file": "Pairs.msf", "line": line, "column": column,
                       "start": start, "length": end - start}, "LSP and compiler locations disagree")
    return {"line": line, "column": column, "text": encoded[2 * start:2 * end].decode("utf-16-le")}


def join_calls(text, preview, export):
    nodes = export["graph"]["nodes"]
    calls = []
    for call, node in zip(preview["calls"], (n for n in nodes if n["op"] == "ClrCall"), strict=True):
        check(call["name"] == node["resource"] and call["id"] == node["id"], "Wrong expanded call")
        check([a["slot"] for a in call["arguments"]] == node["inputs"], "Argument slots disagree")
        check(call["guards"] == node["guards"] and call["after"] == node["after"], "Gates disagree")
        check(call["effect"] == export["clrImports"][0]["effect"], "Effect changed")
        path = [site(text, c, loc) for c, loc in zip(call["callSites"], node["callSites"], strict=True)]
        path.append(site(text, call, node["location"]))
        calls.append({"slot": call["id"], "path": path, "inputs": node["inputs"],
                      "guards": node["guards"], "after": node["after"], "effect": call["effect"]})
    check(len(calls) == 2, "Expected two synthetic Mix calls")
    return calls


def explain(label, text, preview, api):
    exports = []
    expected = ELIGIBLE[label]
    for item, compiled in zip(preview["exports"], api["exports"], strict=True):
        name = item["name"]
        check(name == compiled["name"], "Mismatched export order")
        site(text, item, compiled["location"])
        calls = join_calls(text, item, compiled)
        cpu = compiled.get("cpu")
        check(cpu is not None, "This library compiler predates exports[].cpu metadata")
        strategy = "adaptive-pair" if name in expected else "inline"
        check(cpu["strategy"] == strategy, f"{label}/{name}: expected {strategy}, got {cpu}")
        check(cpu["reason"] and cpu["grainNanoseconds"] > 0, "Missing strategy explanation")
        if strategy == "adaptive-pair":
            ids = [c["slot"] for c in calls]
            check([cpu["left"], cpu["right"]] == ids, "Candidate slots differ from callbacks")
            check(all(c["effect"] == "pure" and not c["after"] and not c["guards"] for c in calls),
                  "Candidate has effects or gates")
            check(calls[0]["path"][0] != calls[1]["path"][0], "Ambiguous outer call locations")
        else:
            check(cpu.get("left") is None and cpu.get("right") is None, "Inline export retained a pair")
        graph = compiled["graph"]
        root = graph["nodes"][graph["result"] - 1]
        exports.append({"name": name, "expectedStrategy": strategy, "cpu": cpu,
                        "resultOp": root["op"], "resultSlot": root["id"], "calls": calls})
    check(len(exports) == 6, "Missing controls")
    return exports


def advice(work, optimizer, exports):
    """Overlay cost-model decisions without treating them as runtime events."""
    plan = work / "plan.json"
    plan.write_bytes(dotnet(LIBRARY, "plan", work / "Pairs.msproj.json"))
    profiles = []
    for workers, cost in [(2, 14_000_000), (1, 14_000_000), (2, 500)]:
        profile = {"workers": workers, "forkNs": 2500, "costNs": {"host.Mix": cost}}
        path = work / "profile.json"
        path.write_text(json.dumps(profile))
        result = json.loads(dotnet(optimizer, "analyze", plan, path))
        check(result["schema"] == "monad.optimization.v1", "Unknown optimizer schema")
        recommendations = []
        for item, predicted in zip(exports, result["exports"], strict=True):
            name, report = item["name"], predicted["report"]
            check(predicted["name"] == name and report["complete"], "Incomplete plan advice")
            check(len(report["alternatives"]) == (2 if name == "Choice" else 1), name)
            for alt in report["alternatives"]:
                decisions = {d["id"]: d for d in alt["decisions"]}
                calls = [decisions[c["slot"]] for c in item["calls"]]
                actions = [d["action"] for d in calls]
                expected = name in ELIGIBLE["initial"] and workers == 2 and cost > profile["forkNs"]
                check(actions.count("fork") == int(expected), f"Wrong fork advice for {name}")
                if name in {"Choice", "Unused"}:
                    check(actions.count("unused") == 1, f"Expected one undemanded call in {name}")
                recommendations.append({"name": name, "predicates": alt["predicates"],
                                        "decisions": [{k: d[k] for k in ("id", "action", "reason", "peer")}
                                                      for d in calls]})
        profiles.append({"hypothetical": profile, "alternatives": recommendations})
    return {"optimizerSha256": sha(optimizer.read_bytes()), "planSha256": sha(plan.read_bytes()),
            "profiles": profiles}


def reject_stale(inputs, previews, builds):
    # Exercise the join itself, independently of the server's version check.
    # A revision can reuse slot IDs, have identical text, or even yield an
    # identical assembly while the metadata for that revision is different.
    rejected = {}
    for revision, stale, expected in [
        (3, "initial", "Argument slots disagree"),
        (4, "initial", "LSP and compiler locations disagree"),
        (5, "repaired", "Effect changed"),
    ]:
        label, text, _ = inputs[revision]
        try:
            join_calls(text, previews[revision]["exports"][0], builds[stale]["exports"][0])
        except ValueError as failure:
            check(str(failure) == expected, f"Unexpected failure: {failure}")
            rejected[label] = expected
        else:
            raise ValueError(f"Stale {stale} metadata accepted for {label}")
    return rejected


def observe(work, exports):
    """Bind the exact initial assembly and attach real events to its source slots."""
    output = work / "out"
    dotnet("build", HERE / "ToolingProbe.csproj", "-c", "Release", "-m:1",
           "--artifacts-path", ARTIFACTS, f"-p:PairDir={output}")
    host = ARTIFACTS / "bin/ToolingProbe/release"
    for dll in ["ToolingPairs.dll", "Monad.Runtime.dll"]:
        check((host / dll).read_bytes() == (output / dll).read_bytes(), "Probe loaded an older binary")
    observed = json.loads(dotnet(host / "ToolingProbe.dll"))
    pair = next(e for e in exports if e["name"] == "Pair")
    sites = {c["slot"]: c["path"][0] for c in pair["calls"]}
    for run in observed["runs"]:
        check(run["expected"] == run["actual"], "Kernel result mismatch")
        events = run["events"]
        check(len(events) == 4 and all(e["export"] == "Pair" for e in events), "Unexpected Pair trace")
        check([e["sequence"] for e in events] == [1, 2, 3, 4], "Unexpected event order")
        reason = events[0]["reason"]
        check(all(e["reason"] == reason for e in events), "Inconsistent scheduling reasons")
        if run["workers"] == 1:
            check(reason == "one-worker", "Worker limit was ignored")
        spans = []
        for slot in sites:
            activity = sorted((e for e in events if e["slot"] == slot), key=lambda e: e["sequence"])
            check([e["phase"] for e in activity] == ["start", "end"], f"Unpaired slot {slot}")
            start, end = activity
            check(start["thread"] == end["thread"] and start["nanoseconds"] <= end["nanoseconds"],
                  f"Malformed interval for slot {slot}")
            spans.append((start["nanoseconds"], end["nanoseconds"]))
        run["overlapNs"] = max(0, min(s[1] for s in spans) - max(s[0] for s in spans))
        if reason != "parallel":
            check(run["overlapNs"] == 0, "Unexpected overlap for inline execution")
    check(observed["runs"][0]["events"][0]["reason"] == "sample", "Missing cold sample")
    observed["sites"] = sites
    observed["version"] = 1
    observed["track"] = "A, correctness and scheduling only"
    return observed


def run(scratch, optimizer, execute):
    inputs = snapshots()
    for shared in ["Monad.Compiler.dll", "Monad.Computation.dll"]:
        check((SERVER.parent / shared).read_bytes() == (LIBRARY.parent / shared).read_bytes(),
              f"Server and CLI resolved different {shared}")
    previews, stats = session(SERVER, [(text, manifest) for _, text, manifest in inputs])
    rows, builds = [], {}
    for (label, text, manifest), preview in zip(inputs, previews, strict=True):
        row = {"case": label, "version": preview["version"], "sourceSha256": sha(text.encode()),
               "manifestSha256": sha(manifest.encode()), "diagnostics": preview["diagnostics"], "exports": []}
        rows.append(row)
        expected_error = {"incomplete": "MS2005", "unbound": "MS5105"}.get(label)
        if expected_error:
            check(not preview["complete"] and not preview["exports"], "Stale candidates on invalid input")
            check(preview["diagnostics"][0]["code"] == expected_error, "Unexpected diagnostic")
            row["expectedError"] = expected_error
            continue
        check(preview["complete"] and not preview["diagnostics"], f"{label}: {preview['diagnostics']}")
        api, proof = compile_snapshot(scratch / label, text, manifest)
        builds[label] = api
        row.update(proof)
        row["exports"] = explain(label, text, preview, api)
    stale = reject_stale(inputs, previews, builds)
    check(rows[0]["apiSha256"] != rows[4]["apiSha256"], "Locations did not change after repair")
    model = advice(scratch / "initial", optimizer, rows[0]["exports"]) if optimizer else None
    execution = observe(scratch / "initial", rows[0]["exports"]) if execute else None
    exports = [export for row in rows for export in row["exports"]]
    metrics = {"versions": len(rows), "builds": len(builds), "exports": len(exports),
               "callSites": sum(len(e["calls"]) for e in exports),
               "candidates": sum(e["cpu"]["strategy"] == "adaptive-pair" for e in exports),
               "sessionNs": stats["sessionNs"], "cliBuildNs": sum(r.get("buildNs", 0) for r in rows)}
    return {"schema": "monad.tooling.v1", "ok": True, "fixture": "synthetic",
            "track": "B, scripted IDE workflow", "provenance": provenance(), "metrics": metrics,
            "limitations": ["Synthetic inputs", "Exploratory timing under contention", "No speedup estimate"], "sdk": dotnet("--version").decode().strip(),
            "python": platform.python_version(), "serverSha256": sha(SERVER.read_bytes()),
            "cliSha256": sha(LIBRARY.read_bytes()), "session": stats, "cases": rows,
            "compilerSha256": sha((LIBRARY.parent / "Monad.Compiler.dll").read_bytes()), "advice": model,
            "staleMetadataRejected": stale, "sameDllAfterFormatting": rows[0]["dllSha256"] == rows[4]["dllSha256"],
            "execution": execution}


def explanation(export):
    cpu = export["cpu"]
    if cpu["strategy"] == "adaptive-pair":
        return f"independent inputs, {cpu['grainNanoseconds']} ns grain threshold"
    if cpu["reason"] == "async-host":
        return "host callbacks are asynchronous"
    if cpu["reason"] == "shared-slot":
        return "the right call consumes the left result"
    if any(call["after"] for call in export["calls"]):
        return "serial ordering waits for the previous call"
    if export["resultOp"] == "Select":
        return "the condition selects just one arm"
    if export["resultOp"] == "ClrCall":
        return f"only slot #{export['resultSlot']} supplies the result"
    return cpu["reason"]


def render(report):
    print("Pairs.msf    Compiler strategy before runtime sampling")
    for row in report["cases"]:
        print(f"\nv{row['version']}  {row['case']}")
        if row["diagnostics"]:
            error = row["diagnostics"][0]
            start = error["range"]["start"]
            print(f"  {start['line']+1}:{start['character']+1}  {error['code']}  {error['message']}  (hints cleared)")
        for export in row["exports"]:
            if row["version"] > 1 and export["name"] != "Pair":
                continue
            cpu = export["cpu"]
            print(f"  {export['name']:<12} {cpu['strategy']:<15} {explanation(export)}")
            for call in export["calls"]:
                path = " → ".join(f"{s['line']}:{s['column']} {s['text']}" for s in call["path"])
                gates = "".join(f"  {key} {call[key]}" for key in ("guards", "after") if call[key])
                print(f"    #{call['slot']}  {path}  inputs {call['inputs']}{gates}")
    if report["advice"]:
        print("\nPair  Hypothetical optimizer decisions")
        for profile in report["advice"]["profiles"]:
            config = profile["hypothetical"]
            decisions = profile["alternatives"][0]["decisions"]
            view = ", ".join(f"#{d['id']} {d['action']} ({d['reason']})" for d in decisions)
            print(f"  workers={config['workers']} cost={config['costNs']['host.Mix']}ns  {view}")
    if report["execution"]:
        print("\nObserved Pair on initial v1   Slot intervals are elapsed time")
        for trial in report["execution"]["runs"]:
            starts = [e for e in trial["events"] if e["phase"] == "start"]
            view = ", ".join(f"#{e['slot']} {e['reason']} on thread {e['thread']}" for e in starts)
            print(f"  workers={trial['workers']} rounds={trial['rounds']}  {view}  overlap {trial['overlapNs']} ns")
    else:
        print("\nEligibility only. No callbacks invoked.")
    print("Evidence in tmp/tooling/evidence.json")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--json", action="store_true", help="print checked JSON instead of the source view")
    parser.add_argument("--optimizer", type=Path, metavar="DLL", help="also check hypothetical optimizer advice")
    parser.add_argument("--observe", action="store_true", help="also execute the generated Pair and check traces")
    args = parser.parse_args()
    OUT.mkdir(parents=True, exist_ok=True)
    build("Experiments/Editor/server")
    build("Experiments/Library")
    with tempfile.TemporaryDirectory(dir=OUT) as temp:
        scratch = Path(temp)
        report = run(scratch, args.optimizer.resolve() if args.optimizer else None, args.observe)
        if args.observe:
            trial = report["execution"]["runs"][-1]
            (scratch / "pair.json").write_text(json.dumps({"name": "Pair", "track": "A", **trial}, indent=2))
            (scratch / "pair.json").replace(OUT / "pair.json")
        data = json.dumps(report, indent=2, ensure_ascii=False)
        evidence = scratch / "evidence.json"
        evidence.write_text(data + "\n", encoding="utf-8")
        evidence.replace(OUT / "evidence.json")
    if args.json:
        print(data)
    else:
        render(report)


if __name__ == "__main__":
    main()
