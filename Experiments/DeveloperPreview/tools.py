# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Small project commands. All source, plan and trace semantics belong to the .NET tools."""
from hashlib import sha256
from io import BytesIO
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
from zipfile import ZipFile, ZipInfo, BadZipFile, ZIP_STORED

ROOT = Path(__file__).resolve().parents[2]
COMPILER = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
RUNNER = ROOT / "Experiments/RecordRunner/bin/Release/net10.0/RecordRunner.dll"
MIB = 1 << 20
PLAN_LIMIT = 0x7FFFFFC7  # .NET byte array capacity
TRANSFORMS = ("give.transform.v1", "give.transform.v2")
# v2 entries carry a linked library. A console has a standalone entry package.
CONSOLES = ("give.entries.v1", *(f"give.entries.v{i}" for i in range(3, 19)), "give.entries.v20", "give.entries.wide.v1")
BUNDLE_LIMITS = {  # maximum stored bytes for plan.json and the whole ZIP
    "give.bundle.v1": (3 * MIB, 6 * MIB),
    **{f"give.bundle.v{n}": (PLAN_LIMIT, PLAN_LIMIT + 3 * MIB) for n in range(2, 40)},
}
FAILURES = {"Bounds", "Contract", "InvalidValue", "DivisionByZero", "Overflow"}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def read(path, limit):
    require(not path.is_symlink() and path.is_file(), f"Expected a regular file at {path}.")
    with path.open("rb") as f:
        # Avoid reserving the maximum for a small regular file.
        data = f.read(min(limit, os.fstat(f.fileno()).st_size) + 1)
        require(not f.read(1), f"{path} changed or exceeds {limit} bytes.")
    require(len(data) <= limit, f"{path} exceeds {limit} bytes.")
    return data


def pairs(items):
    result = dict(items)
    require(len(result) == len(items), "Duplicate JSON key.")
    return result


def parse(data):
    def invalid(token):
        raise ValueError(f"Invalid JSON number {token}.")
    return json.loads(data.decode("utf-8-sig"), object_pairs_hook=pairs, parse_constant=invalid)


def encode(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"), allow_nan=False).encode() + b"\n"


def dotnet(*args, data=None):
    result = subprocess.run(["dotnet", *args], input=data, stdout=subprocess.PIPE)
    require(result.returncode == 0, f"{args[0].stem} failed.")
    return result.stdout


def create(target):
    # An incomplete checkout must not leave a partial starter in the way
    # of the next attempt. Read the same three inputs used by test and bundle.
    source = ROOT / "examples/print/Booklet.gv"
    files = project(source)
    saved_tests(files[source.name + ".tests.json"])
    try:
        target.mkdir(parents=True)
    except FileExistsError:
        raise ValueError(f"{target} already exists. Choose a new directory, for example 'give new my-shop'.")
    for name, contents in files.items():
        with (target / name).open("xb") as output:
            output.write(contents)
    print(target / source.name)


def dependencies(step):
    item = step.get("activity", step)
    if item["guards"]:
        yield "when " + refs(item["guards"])
    if item["after"]:
        yield "wait for success of " + refs(item["after"])
    if step["previous"]:
        yield f"wait for %{step['previous']} to settle"
    if step.get("predecessors"):
        yield "wait for " + refs(step["predecessors"]) + " to settle"


def inspect(source, argument):
    capture = dotnet(COMPILER, "project-inspect", source)
    trace = parse(capture)
    if "entry" in trace:
        kind = "Retained transform" if trace["version"] in TRANSFORMS else "Console"
        require(argument is None, f"{kind} inspection is static. Use give run to execute the program.")
        print(source.name, trace["version"], "static")
        if kind == "Retained transform":
            print("Retained dependencies", ", ".join(trace["dependencies"]) or "none")
        print(f"{trace['entry']} returns %{trace['result']} and settles {refs(trace['completion'])}")
        for step in trace["steps"]:
            notes = [f"  %{step['slot']} {step['name']}({refs(step['inputs'])})"]
            if step.get("textBytes") is not None:
                notes.append(f"{step['textBytes']} UTF-8 bytes")
            if step["effect"] != "Pure":
                notes.append(f"{step['effect']} on {step['resource']}")
            notes.extend(dependencies(step))
            if not step["possible"]:
                notes.append("outside possible demand")
            print(" · ".join(notes))
        return
    seen = {}
    replay = None
    if argument is not None:
        with tempfile.TemporaryDirectory() as work:
            descriptor = Path(work) / "trace.json"
            descriptor.write_bytes(capture)
            replay = parse(dotnet(RUNNER, "--trace", descriptor, argument))
        for event in replay["events"]:
            seen.setdefault((event["function"], event["slot"]), []).append(event)
    print(source.name, trace["plan"]["schema"], "recorded" if replay else "static")
    for export in trace["plan"]["body"]["exports"]:
        fn, plan = export["name"], export["plan"]
        print(f"{fn} returns %{plan['result']} and settles {refs(plan['roots'])}")
        for step, pos in zip(plan["steps"], trace["locations"][fn], strict=True):
            item = step["activity"]
            slot = item["id"]
            notes = [f"  %{slot} {item['name']}({refs(item['inputs'])})", f"line {pos['line']}:{pos['column']}"]
            if "text" in item:
                notes.append(f"{len(item['text'].encode())} UTF-8 bytes")
            elif item["form"] == "constant":
                notes.append(str(item["literal"]))
            notes.extend(dependencies(step))
            events = seen.get((fn, slot), [])
            if events:
                event = events[-1]
                if len(events) > 1:
                    notes.append(f"{len(events)} visits, last")
                value = json.dumps(event["value"], ensure_ascii=False) if item["type"] == "text" else event["value"]
                notes.append(event["phase"] + " " + value)
                if event["proven"]:
                    notes.append("proven safe")
                if event["handledBy"]:
                    notes.append("handled by " + event["handledBy"])
            elif replay:
                notes.append("unseen in prefix" if replay["truncated"] else "unused in this execution")
            print(" · ".join(notes))
    if replay:
        print("Outcome", replay["failure"] or "success")


def refs(slots):
    return ", ".join(("%" if n > 0 else "!%") + str(abs(n)) for n in slots)


def project(source):
    name = source.name
    require(name.endswith(".gv"), "Expected a .gv source.")
    files = {name: read(source, MIB), name + ".json": read(Path(str(source) + ".json"), 16384),
             name + ".tests.json": read(Path(str(source) + ".tests.json"), MIB)}
    require(parse(files[name + ".json"]) == {"schema": "give.project.v3", "source": name},
            "Expected an adjacent give.project.v3 manifest naming this source.")
    return files


def saved_tests(data):
    tests = parse(data)
    require(isinstance(tests, dict) and set(tests) == {"schema", "cases"} and tests["schema"] == "give.tests.v1"
            and isinstance(tests["cases"], list) and 1 <= len(tests["cases"]) <= 256, "Expected 1..256 give.tests.v1 cases.")
    return tests


def test(name, files, work, legacy=False, replay=False, archive=None, expected_plan=None, imports=()):
    tests = saved_tests(files[name + ".tests.json"])
    plan = work / "plan.json"
    mode = rebuild_options(archive, replay) + (["--legacy-text"] if legacy else [])
    plan.write_bytes(dotnet(COMPILER, "console-plan" if imports else "project-plan", *imports, *mode, work / name))
    plan_bytes = read(plan, PLAN_LIMIT)
    if expected_plan is not None:
        require(plan_bytes == expected_plan, "Bundled plan differs from this compiler's output.")
    model = parse(plan_bytes)
    if model["schema"] in CONSOLES:
        for i, case in enumerate(tests["cases"], 1):
            require(isinstance(case, dict) and set(case) in ({"input", "stdout", "exit"}, {"input", "stdout", "failure"})
                    and isinstance(case["input"], str) and isinstance(case["stdout"], str), f"Invalid console test {i}.")
            command = ["dotnet", RUNNER]
            if "failure" in case:
                require(isinstance(case["failure"], str) and case["failure"] in FAILURES,
                        f"Unknown failure in console test {i}.")
                # The runner compares the execution fault by category. A parse,
                # input or link error must never count as the expected failure.
                command.extend(["--expect-console-failure", case["failure"]])
                status = 0
            else:
                status = case["exit"]
                require(type(status) is int and 0 <= status <= 125, f"Invalid exit in console test {i}.")
            run = subprocess.run([*command, plan, "-"], input=case["input"].encode(), capture_output=True)
            expected = case["stdout"].encode()
            reason = run.stderr.decode("utf-8", "replace").strip()[:256]
            require(not run.stderr, f"Console case {i} failed. {reason}")
            require(run.returncode == status,
                    f"Console case {i} failed. Expected exit {status}, got {run.returncode}.")
            require(run.stdout == expected,
                    f"Console case {i} failed. Expected output {expected[:128]!r}, got {run.stdout[:128]!r}.")
        count = len(tests["cases"])
        print(f"PASS {name} · {count} console case{'s' if count != 1 else ''}")
        return plan_bytes
    trace = work / "trace.json"
    transform = model["schema"] in TRANSFORMS
    if not transform:
        trace.write_bytes(dotnet(COMPILER, "project-trace", *mode, work / name))
        require(parse(trace.read_bytes())["plan"] == model, "Inconsistent source snapshot.")
    for i, case in enumerate(tests["cases"], 1):
        require(isinstance(case, dict) and set(case) in ({"input", "value"}, {"input", "failure"})
                and isinstance(case["input"], str), f"Invalid test case {i}.")
        data = case["input"].encode()
        if "failure" in case:
            require(isinstance(case["failure"], str) and case["failure"] in FAILURES, f"Unknown failure in test {i}.")
            command = ["--transform-outcome", plan] if transform else ["--trace", trace]
            key, actual = "failure", parse(dotnet(RUNNER, *command, "-", data=data))["failure"]
        else:
            key, actual = "value", parse(dotnet(RUNNER, plan, "-", data=data))
        require(encode(actual) == encode(case[key]), f"Case {i} expected {case[key]!r}, got {actual!r}.")
    print(f"PASS {name} · {len(tests['cases'])} cases")
    return plan_bytes


ORIGINAL_LAYOUT = frozenset(f"give.bundle.v{i}" for i in range(1, 6))
LEGACY_FOREACH = frozenset(f"give.bundle.v{i}" for i in range(1, 27))


def rebuild_options(schema, original):
    # Only verification supplies a version. Older v1–v5 bundles already
    # request original expansion, including the original serial rules.
    if schema in {f"give.bundle.v{i}" for i in range(6, 27)}:
        return ["--rebuild-pinned", schema]
    return ["--rebuild-original"] if original else []


def bundle_schema(work, name, legacy, replay=False, expected=None):
    mode = rebuild_options(expected, replay)
    if expected is not None or legacy:
        feature = {"give.bundle.v39": "--tail-call-source",
                   "give.bundle.v38": "--private-collection-source",
                   "give.bundle.v37": "--cursor-source",
                   "give.bundle.v36": "--union-source",
                   "give.bundle.v35": "--counted-start-source",
                   "give.bundle.v34": "--generic-statements-source",
                   "give.bundle.v33": "--nested-field-source",
                   "give.bundle.v32": "--inference-source",
                   "give.bundle.v31": "--collection-source",
                   "give.bundle.v30": "--projection-source",
                   "give.bundle.v29": "--record-transform-source",
                   "give.bundle.v28": "--list-source",
                   "give.bundle.v27": "--expression-source", "give.bundle.v26": "--typed-local-source",
                   "give.bundle.v25": "--predicate-source", "give.bundle.v24": "--update-source",
                   "give.bundle.v23": "--record-state-source",
                   "give.bundle.v22": "--pair-source", "give.bundle.v21": "--array-source"}
        mode.append(feature.get(expected, "--no-array-source"))
    schema = dotnet(COMPILER, "project-bundle-schema", *mode, work / name).decode().strip()
    if legacy:
        require(schema != "give.bundle.v39", "Bounded tail calls require current Give.")
        require(schema != "give.bundle.v38", "Private collection fields in arrays require current Give.")
        require(schema != "give.bundle.v37", "Cursor loops require current Give.")
        require(schema != "give.bundle.v36", "Closed unions require current Give.")
        require(schema != "give.bundle.v35", "Explicit loop starts require current Give.")
        require(schema != "give.bundle.v34", "Generic statements require current Give.")
        require(schema != "give.bundle.v33", "Constructed record fields and fixed type arguments require current Give.")
        require(schema != "give.bundle.v32", "Inferred generic calls require current Give.")
        require(schema != "give.bundle.v31", "Guarded generic foreach, integer index arithmetic, fixed int or bool storage and private unary fields require current Give.")
        require(schema != "give.bundle.v30", "Projected generic foreach requires current Give.")
        require(schema != "give.bundle.v29", "Record transforms require current Give.")
        require(schema != "give.bundle.v28", "Trailing commas and generic foreach require current Give.")
        require(schema != "give.bundle.v27", "These expressions require give.bundle.v27. Remove --legacy-text.")
        require(schema != "give.bundle.v26", "Typed locals require give.bundle.v26. Remove --legacy-text.")
        require(schema != "give.bundle.v25", "Theorems and predicates require give.bundle.v25. Remove --legacy-text.")
        require(schema != "give.bundle.v24", "Writable arguments require give.bundle.v24. Remove --legacy-text.")
        require(schema != "give.bundle.v23", "Record loop state requires give.bundle.v23. Remove --legacy-text.")
        require(schema != "give.bundle.v22", "Two-parameter templates require give.bundle.v22. Remove --legacy-text.")
        require(schema != "give.bundle.v21", "Array storage requires give.bundle.v21. Remove --legacy-text.")
        require(schema != "give.bundle.v20", "Generic helpers require give.bundle.v20. Remove --legacy-text.")
        require(schema != "give.bundle.v19", "Frozen lines require give.bundle.v19. Remove --legacy-text.")
        require(schema != "give.bundle.v18", "Checked build initializers require give.bundle.v18. Remove --legacy-text.")
        require(schema != "give.bundle.v17", "Byte constants and string concatenation with char require give.bundle.v17. Remove --legacy-text.")
        require(schema != "give.bundle.v16", "Retained recovery requires give.bundle.v16. Remove --legacy-text.")
        require(schema != "give.bundle.v15", "Text comparisons and scalar loops require give.bundle.v15. Remove --legacy-text.")
        require(schema != "give.bundle.v14", "Record loop returns require give.bundle.v14. Remove --legacy-text.")
        require(schema != "give.bundle.v13", "Primitive additions require give.bundle.v13. Remove --legacy-text.")
        require(schema != "give.bundle.v12", "Contextual variable names require give.bundle.v12. Remove --legacy-text.")
        require(schema != "give.bundle.v11", "Type tests in value expressions require give.bundle.v11. Remove --legacy-text.")
        require(schema != "give.bundle.v10", "Loop field captures require give.bundle.v10. Remove --legacy-text.")
        require(schema != "give.bundle.v9", "Arithmetic operators require give.bundle.v9. Remove --legacy-text.")
        require(schema != "give.bundle.v8", "Local functions require give.bundle.v8. Remove --legacy-text.")
        require(schema != "give.bundle.v7", "Compositional blocks require give.bundle.v7. Remove --legacy-text.")
        require(schema != "give.bundle.v5", "Loops require give.bundle.v5. Remove --legacy-text.")
        require(schema != "give.bundle.v4", "Indexing or local entry views require give.bundle.v4. Remove --legacy-text.")
        return "give.bundle.v1"
    return schema


def bundle(name, sources, plan, schema):
    plan_limit, zip_limit = BUNDLE_LIMITS[schema]
    require(len(plan) <= plan_limit, f"{schema} plan exceeds {plan_limit} bytes.")
    payload = {**sources, "plan.json": plan}
    manifest = {"schema": schema, "source": name,
                "sha256": {file: sha256(data).hexdigest() for file, data in payload.items()}}
    payload["bundle.json"] = encode(manifest)
    buffer = BytesIO()
    with ZipFile(buffer, "w") as output:
        for filename, data in sorted(payload.items()):
            item = ZipInfo(filename)
            item.create_system = 3
            item.external_attr = 0o100644 << 16
            output.writestr(item, data)
    data = buffer.getvalue()
    require(len(data) <= zip_limit, f"{schema} archive exceeds {zip_limit} bytes.")
    return data


def publish(path, data):
    # Complete the archive before exposing the name. Never replace an existing file.
    with tempfile.TemporaryDirectory(dir=path.parent) as tmp:
        pending = Path(tmp) / "pending"
        pending.write_bytes(data)
        os.link(pending, path)
    print(path, sha256(data).hexdigest())


def verify(path, work):
    data = read(path, max(limit for _, limit in BUNDLE_LIMITS.values()))
    with ZipFile(BytesIO(data)) as archive:
        entries = archive.infolist()
        require(len(entries) == 5 and len(set(archive.namelist())) == 5 and
                all(e.compress_type == ZIP_STORED and e.file_size == e.compress_size <= PLAN_LIMIT
                    and not e.flag_bits & 1 for e in entries), "Invalid bundle entries.")
        require(archive.getinfo("bundle.json").file_size <= 16384, "Oversized bundle manifest.")
        header = parse(archive.read("bundle.json"))
        schema = header["schema"]
        require(isinstance(schema, str) and schema in BUNDLE_LIMITS, "Unsupported bundle version.")
        plan_limit, zip_limit = BUNDLE_LIMITS[schema]
        require(len(data) <= zip_limit and archive.getinfo("plan.json").file_size <= plan_limit,
                f"Oversized {schema} bundle.")
        legacy = schema == "give.bundle.v1"
        name = header["source"]
        safe_name(name)
        limits = {name: MIB, name + ".json": 16384, name + ".tests.json": MIB}
        require(set(archive.namelist()) == set(limits) | {"bundle.json", "plan.json"}, "Unexpected bundle files.")
        for file, size in limits.items():
            require(archive.getinfo(file).file_size <= size, "Oversized bundle source.")
            (work / file).write_bytes(archive.read(file))
        sources = project(work / name)
        expected_plan = archive.read("plan.json")
        require(data == bundle(name, sources, expected_plan, schema), "Bundle bytes or hashes changed.")
    # Verification has already reconstructed the exact archive. Preserve the
    # original bytes for both hash checks. Only the private rebuild copy sees
    # inferred loop types for an old int annotation, including inside helpers.
    if schema in LEGACY_FOREACH and b"foreach" in sources[name]:
        (work / name).write_bytes(dotnet(COMPILER, "project-legacy-loop-source", work / name))
    replay = schema in ORIGINAL_LAYOUT
    rebuilt_schema = bundle_schema(work, name, legacy, replay, schema)
    if schema == "give.bundle.v6" and rebuilt_schema in ORIGINAL_LAYOUT:
        rebuilt_schema = schema
    require(schema == rebuilt_schema, "Bundled schema differs from this source's requirements.")
    # Check the rebuilt bytes before any case can print a passing result.
    test(name, sources, work, legacy, replay, archive=schema, expected_plan=expected_plan)
    print("PASS hashes and byte-for-byte rebuild", sha256(data).hexdigest())


def safe_name(name):
    require(isinstance(name, str) and re.fullmatch(r"[A-Za-z0-9_][A-Za-z0-9_.-]{0,110}\.gv", name),
            "Bundle source needs a short ASCII .gv filename without a path.")


def main(command, filename, extra=None, *, legacy=False, replay=False, imports=()):
    path = Path(filename)
    if command == "new":
        return create(path)
    if command == "inspect":
        return inspect(path, extra)
    with tempfile.TemporaryDirectory() as tmp:
        work = Path(tmp)
        if command == "verify":
            return verify(path, work)
        if command == "bundle":
            safe_name(path.name)
        files = project(path)
        for filename, data in files.items():
            (work / filename).write_bytes(data)
        if command == "bundle":
            schema = bundle_schema(work, path.name, legacy, replay)
        plan = test(path.name, files, work, legacy, replay=replay or legacy, imports=imports)
        if command == "bundle":
            if not (replay or legacy) and schema in ORIGINAL_LAYOUT:
                # Keep an older pin when its exact rebuild still matches.
                prior = subprocess.run(["dotnet", COMPILER, "project-plan", "--rebuild-original",
                                        *(["--legacy-text"] if schema == "give.bundle.v1" else []),
                                        work / path.name], capture_output=True)
                if prior.returncode != 0 or prior.stdout != plan or parse(plan)["schema"] in (*TRANSFORMS, "give.scalar.wide.v1"):
                    schema = "give.bundle.v6"
            publish(Path(extra), bundle(path.name, files, plan, schema))


if __name__ == "__main__":
    try:
        command, *arguments = sys.argv[1:]
        mode = arguments[0] if command in ("test", "bundle") and len(arguments) > 1 else None
        legacy = mode == "--legacy-text"
        replay = mode == "--rebuild-original"
        if command == "test" and mode in ("--source", "--module"):
            main(command, arguments[-1], imports=arguments[:-1])
        else:
            main(command, *(arguments[1:] if legacy or replay else arguments), legacy=legacy, replay=replay)
    except (OSError, ValueError, KeyError, TypeError, RecursionError, BadZipFile, NotImplementedError) as error:
        sys.exit(f"give {sys.argv[1]} failed · {error}")
