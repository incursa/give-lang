#!/usr/bin/env python3
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise the public Library CLI, its plans, and the exact API shipped with CIL."""

import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile


HERE = Path(__file__).resolve().parent
EXP = HERE.parent


def require(condition, message):
    if not condition:
        raise AssertionError(message)


def run(*args, status=0):
    reply = subprocess.run(["dotnet", *args], capture_output=True, text=True, timeout=90)
    require(reply.returncode == status,
            f"{args} expected exit {status}, got {reply.returncode}\n{reply.stdout}\n{reply.stderr}")
    if status:
        require("MS5299" in reply.stderr and not reply.stdout,
                f"Expected manifest diagnostic without partial output: {reply}")
    return reply.stdout


def read(path):
    return json.loads(path.read_text(encoding="utf-8"))


def inspect(cli, project, target, version):
    # The plan and the DLL metadata come from separate processes.
    wire = json.loads(run(cli, "plan", project))
    require(wire["schema"] == f"monad.computation.v{version}", project)
    run(cli, "build", project, target)
    api = read(target / "api.json")
    require(api["schema"] == f"monadsharp.library.v{version}", (project, api["schema"]))
    source = read(project)
    for filename, field in ((source["assembly"] + ".dll", "assemblySha256"),
                            ("Monad.Runtime.dll", "runtimeSha256")):
        digest = hashlib.sha256((target / filename).read_bytes()).hexdigest()
        require(api[field].lower() == digest, filename)
    for export_list in (wire["exports"], api["exports"]):
        require([e["name"] for e in export_list] == source["exports"], "Export names or order")
    contracts = {c["name"]: c for c in source["clrImports"]}
    result = {}
    for export, details in zip(wire["exports"], api["exports"]):
        name, plan = export["name"], export["plan"]
        graph = details["graph"]
        nodes = graph["nodes"]
        require(len(nodes) == len(plan["steps"]) and plan["result"] == graph["result"], name)
        # Reconstruct claims from the fixture's declarations, never the plan's
        # redundant predecessor/roots fields or api.json's access records.
        last, access, used = {}, [], set()
        for slot, (step, node) in enumerate(zip(plan["steps"], nodes), 1):
            activity = step["activity"]
            where = f"{name} slot {slot}"
            require(activity["id"] == node["id"] == slot, where)
            for key in ("guards", "inputs", "after"):
                require(activity[key] == node[key], (where, key))
            previous = None
            if node["op"] == "ClrCall":
                callback = node["resource"]
                used.add(callback)
                declaration = contracts[callback]
                require(activity["name"] == "host." + callback, where)
                require(activity["effect"] == declaration["effect"], where)
                receiver = declaration.get("resource")
                require(activity["resource"] == receiver, where)
                if "groups" in declaration:
                    groups = declaration["groups"]
                    claims = [(receiver, group) for group in groups]
                    before = sorted({last[key] for key in claims if key in last})
                    require(activity["groups"] == groups and step["predecessors"] == before, where)
                    access.append(dict(id=slot, resource=receiver, groups=groups, predecessors=before))
                    for key in claims:
                        last[key] = slot
                elif receiver:
                    previous = last.get((receiver, None))
                    last[receiver, None] = slot
            require(step["previous"] == previous, (where, "previous"))
            if version == 1:
                require("groups" not in activity and "predecessors" not in step, "v1 changed")
        require(details["clrImports"] == [c for n, c in contracts.items() if n in used], name)
        roots = [plan["result"], *sorted(set(last.values()) - {plan["result"]})]
        require(plan["roots"] == roots, (name, roots))
        require(details["access"] == access and details["roots"] == roots, (name, access, roots))
        result[name] = (plan, nodes)
    return result


def examples(cli, work):
    inspect(cli, EXP / "Dialogue/Rules/Dialogue.msproj.json", work / "legacy", 1)
    pilot = inspect(cli, EXP / "ResourcePilot/Rules/Cursors.msproj.json", work / "pilot", 2)
    plan, _ = pilot["AdvanceBoth"]
    calls = [s for s in plan["steps"] if s["activity"]["effect"] == "ordered"]
    require([s["activity"]["name"] for s in calls] ==
            ["host.AdvanceLeft", "host.AdvanceRight", "host.Snapshot"], "Pilot callback order")
    require([s["predecessors"] for s in calls] == [[], [], [5, 6]] and plan["roots"] == [7],
            "Snapshot must wait for both moves and count once")
    require(calls[-1]["activity"]["inputs"] == [3, 4], "Snapshot consumes only the labels")

    rules = Path(shutil.copytree(HERE / "Rules", work / "Two Projects"))
    project = rules / "Checks.msproj.json"
    cases = inspect(cli, project, work / "contracts", 2)
    mix, nodes = cases["Mix"]
    require(mix["roots"] == [1, 4, 7, 10, 11], "Result and distinct group tails")
    require(nodes[4]["location"]["file"] == "Shared/Helpers.msf" and
            nodes[4]["callSites"][0]["file"] == "Checks.msf", "Cross-project caller")
    require(mix["steps"][4]["activity"]["guards"] == [1] and
            mix["steps"][4]["predecessors"] == [2, 3] and
            mix["steps"][6]["predecessors"] == [5], "Guarded join followed by a double claim")
    require(cases["Fork"][0]["roots"] == [1, 2, 3, 4], "Distinct case-sensitive group tails")
    require(cases["Tail"][0]["roots"] == [2], "Shared result and two tails")
    second = cases["Sequence"][0]["steps"][2]
    require(second["predecessors"] == [] and second["activity"]["after"] == [2],
            "Explicit serial edges remain separate from conflicting resources")

    # A second root reuses the same helper with a changed receiver and a maximum-size claim.
    alternate = read(project)
    alternate["clrImports"][3]["resource"] = "pair"
    alternate["clrImports"][4]["groups"] = ["_" * 200, *[f"g{i}" for i in range(15)]]
    other = rules / "Alternate.msproj.json"
    other.write_text(json.dumps(alternate), encoding="utf-8")
    changed = inspect(cli, other, work / "alternate", 2)["Mix"][0]
    require(changed["roots"] == [1, 7, 10, 11] and changed["steps"][4]["predecessors"] == [3, 4],
            "The second project must recompute receiver aliases")
    # Versioning depends on the selected exports. The unused helpers still bind.
    alternate["exports"] = ["Legacy"]
    other.write_text(json.dumps(alternate), encoding="utf-8")
    inspect(cli, other, work / "legacy-only", 1)
    print("PASS v1 Dialogue, v2 cursor pilot, shared helpers, joins, guards, roots and exact group bounds")
    return project


def rejected(cli, project):
    original = read(project)
    output = project.parent / "forbidden"
    count = 0

    def reject(text):
        nonlocal count
        project.write_text(text, encoding="utf-8")
        run(cli, "plan", project, status=1)
        run(cli, "build", project, output, status=1)
        require(not output.exists(), "Invalid project published output")
        count += 1

    for value in (None, [], ["x", "x"], [f"g{i}" for i in range(17)], ["g" * 201],
                  [None], [2], [""], ["9x"], ["x y"], ["x.y"], ["x-"], ["é"], "x", {}):
        first = dict(original["clrImports"][0], groups=value)
        reject(json.dumps(dict(original, clrImports=[first, *original["clrImports"][1:]])))
    for effect in ("read", "pure"):
        first = dict(original["clrImports"][0], effect=effect)
        del first["resource"]
        reject(json.dumps(dict(original, clrImports=[first, *original["clrImports"][1:]])))
    first = dict(original["clrImports"][0])
    del first["resource"]
    reject(json.dumps(dict(original, clrImports=[first, *original["clrImports"][1:]])))
    legacy = dict(original["clrImports"][5], name="Unused", resource="pair")
    for imports in ([legacy, *original["clrImports"]], [*original["clrImports"], legacy]):
        reject(json.dumps(dict(original, clrImports=imports)))
    reject(json.dumps(original).replace('"groups": ["left"]', '"groups": ["x"], "groups": ["left"]', 1))
    duplicate = dict(original["clrImports"][0], groups=["other"])
    reject(json.dumps(dict(original, clrImports=[*original["clrImports"], duplicate])))
    child = project.parent / "Shared/Helpers.msproj.json"
    child_import = dict(original["clrImports"][0], name="ChildMethod")
    child.write_text(json.dumps(dict(read(child), clrImports=[child_import])), encoding="utf-8")
    reject(json.dumps(original))
    print(f"PASS {count} malformed declarations rejected by both plan and build")


def runner_checks(cli, runner, work):
    # Compile an actual Dialogue plan before and after changing its access contract.
    project = Path(shutil.copytree(EXP / "Dialogue/Rules", work / "dialogue")) / "Dialogue.msproj.json"
    wire = work / "terminal.json"

    def execute(document, export, code, output):
        wire.write_text(json.dumps(document), encoding="utf-8")
        args = ["prompt", "stdin", "confirmation"] if export == "Pause" else ["sample"]
        reply = subprocess.run(["dotnet", runner, "run", wire, export, *args],
                               text=True, input="answer\n", capture_output=True, timeout=15)
        require(reply.returncode == code and reply.stdout == output,
                (export, reply.returncode, reply.stdout, reply.stderr))
        if export == "Pause" and code:
            require("grouped" in reply.stderr.lower(), f"Missing capability diagnostic: {reply.stderr}")

    legacy = json.loads(run(cli, "plan", project))
    execute(legacy, "Pause", 0, "prompt\nconfirmation\n")
    manifest = read(project)
    for declaration in manifest["clrImports"]:
        if declaration["effect"] == "ordered":
            declaration["groups"] = ["stdio"]
    manifest["exports"] = ["Pause", "Echo"]
    with (project.parent / "Conversation.msf").open("a", encoding="utf-8") as source:
        source.write("\ntext Echo(text value){return value;}\n")
    project.write_text(json.dumps(manifest), encoding="utf-8")
    document = json.loads(run(cli, "plan", project))
    require(document["schema"] == "monad.computation.v2", "Grouped terminal methods")
    execute(document, "Pause", 1, "")
    execute(document, "Echo", 0, "")

    # Select a supported export. Rejection must come from document validation,
    # even though none of the modified operations would otherwise be executed.
    pause = document["exports"][0]["plan"]
    for obj, key, forged in ((document, "schema", "monad.computation.v1"),
                             (pause, "roots", [pause["result"]]),
                             (pause["steps"][4], "previous", 4),
                             (pause["steps"][4], "predecessors", []),
                             (pause["steps"][4]["activity"], "groups", ["stdio", "stdio"])):
        original = obj[key]
        obj[key] = forged
        execute(document, "Echo", 1, "")
        obj[key] = original
    # Keep every predecessor and root consistent so only invalid group spelling can reject this.
    for step in pause["steps"]:
        if "groups" in step["activity"]:
            step["activity"]["groups"] = ["é"]
    execute(document, "Echo", 1, "")
    print("PASS v1 transcript, grouped terminal refused before output, v2 Echo and 6 altered plans")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--library", type=Path, help="Existing Release Monad.Library.dll")
    parser.add_argument("--runner", type=Path, help="Existing Release PlanRunner.dll")
    args = parser.parse_args()
    base = EXP.parent / "tmp"
    base.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="resource contract ", dir=base) as path:
        work = Path(path)
        feed = work / "feed"
        feed.mkdir()

        def build(project, filename):
            tool = work / project
            run("build", EXP / project, "-c", "Release", "-m:1", "-o", tool,
                "--artifacts-path", work / "build", f"-p:RestoreSources={feed}")
            return tool / filename

        cli = args.library or build("Library", "Monad.Library.dll")
        runner = args.runner or build("PlanRunner", "PlanRunner.dll")
        runner_checks(cli, runner, work)
        rejected(cli, examples(cli, work))


if __name__ == "__main__":
    main()
