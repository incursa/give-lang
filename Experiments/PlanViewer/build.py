# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build an offline plan explorer with an optional measured stream trace."""
import argparse
import base64
from array import array as offsets
import hashlib
from bisect import bisect_right
import json
from pathlib import Path
import re

HERE = Path(__file__).resolve().parent
VERSIONS = tuple(f"monad.computation.v{n}" for n in range(1, 9))


def require(ok, message):
    if not ok:
        raise ValueError(message)


def unique(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, "Duplicate JSON property")
        result[key] = value
    return result


def name(value):
    return isinstance(value, str) and bool(value.strip()) and len(value) <= 4096


def array(items, limit=256):
    return isinstance(items, list) and len(items) <= limit


def slot(i, limit):
    return type(i) is int and 0 < i <= limit


def check_lines(value, slot_id):
    offset = count = 0
    while offset < len(value):
        count += 1
        require(count <= 65536, f"Too many lines at slot {slot_id}")
        require(len(value) - offset >= 4, f"Incomplete length of line {count} at slot {slot_id}")
        size = int.from_bytes(value[offset:offset+4], "little")
        offset += 4
        require(size <= len(value) - offset, f"Truncated line {count} at slot {slot_id}")
        try:
            value[offset:offset+size].decode("utf-8")
        except UnicodeDecodeError:
            raise ValueError(f"Invalid UTF-8 in line {count} at slot {slot_id}") from None
        offset += size


# The document profile follows exact pure signatures. For instance, a
# user call named CountAppend does not by itself assign length semantics.
COLUMN_TYPES = frozenset("bit char byte sbyte short ushort int uint long ulong bool bytes text lines".split())


def operation_version(a, steps):
    op, result = a["name"], a["type"]
    args = [steps[i-1]["activity"]["type"] for i in a["inputs"]]
    if result == "int":
        if op in ("CountAppend", "CountReplace") and args == ["int", "int"]:
            return 8
        if op == "RecordReady" and len(args) == 1 and args[0].startswith("record."):
            return 8
    if op == "CodePointRange" and result == "text" and args == ["text", "int", "int"]:
        return 7
    kind, _, typ = op.partition(".")
    if typ in COLUMN_TYPES and (result, args) == {
            "ColumnCount": ("int", ["bytes"]),
            "ColumnGet": (typ, ["bytes", "int"]),
            "ColumnAppend": ("bytes", ["bytes", typ]),
            "ColumnSet": ("bytes", ["bytes", "int", typ])
    }.get(kind):
        return 6
    return 1


def check_plan(plan):
    steps, result = plan["steps"], plan["result"]
    require(array(steps) and slot(result, len(steps)), "Invalid step count or result")
    groups_by_resource, tails, guards = {}, {}, [[]]
    version, literal_bytes = 1, 0
    argc = 0
    for i, step in enumerate(steps, 1):
        a = step["activity"]
        form, effect, resource = a["form"], a.get("effect", "pure"), a.get("resource")
        inputs, tests, after = a["inputs"], a["guards"], a["after"]
        literal = a.get("literal")
        error = f"Invalid activity at slot {i}"
        require(type(a["id"]) is int and a["id"] == i and name(a["name"]) and name(a["type"]), error)
        require(form in ("argument", "constant", "apply", "select") and
                effect in ("pure", "read", "ordered") and (effect == "pure" or form == "apply"), error)
        require(all(array(v) for v in (inputs, tests, after)), error)
        require(all(slot(j, i-1) for j in inputs + after) and len(set(after)) == len(after), error)
        if "bytes" in a:
            require(form == "constant" and (a["name"], a["type"]) in (("Bytes", "bytes"), ("Lines", "lines"))
                    and not inputs and a["literal"] is None and "text" not in a
                    and isinstance(a["bytes"], str) and len(a["bytes"]) <= 1398104, error)
            value = base64.b64decode(a["bytes"], validate=True)
            require(base64.b64encode(value).decode("ascii") == a["bytes"], error)
            literal_bytes += len(value)
            require(literal_bytes <= 1 << 20, f"Constants exceed 1 MiB at slot {i}")
            if a["name"] == "Lines":
                check_lines(value, i)
                version = max(version, 5)
            else:
                version = max(version, 4)
        elif "text" in a:
            require(form == "constant" and a["name"] == "Text" and a["type"] == "text"
                    and not inputs and a["literal"] is None and isinstance(a["text"], str), error)
            version = max(version, 3)
            literal_bytes += len(a["text"].encode("utf-8"))
            require(literal_bytes <= 1 << 20, f"Text exceeds 1 MiB at slot {i}")
        elif form in ("argument", "constant"):
            require(form != "constant" or a["name"] not in ("Lines", "Bytes", "Text"), error)
            require(not inputs and type(literal) is int and -2**31 <= literal < 2**31, error)
        else:
            require(literal is None, error)
        if form == "apply" and effect == "pure":
            version = max(version, operation_version(a, steps))
        if form == "argument":
            require(i == argc+1 and literal == argc and not tests and not after, error)
            argc += 1
        if form == "select":
            require(len(inputs) == 3, error)
        for k, g in enumerate(tests):
            require(type(g) is int and slot(abs(g), i-1), error)
            scope = guards[abs(g)]
            require(len(scope) <= k and tests[:len(scope)] == scope, f"Invalid guard scope at slot {i}")
        for k, j in enumerate(inputs):
            scope = guards[j]
            branch = form == "select" and k > 0
            require(tests[:len(scope)] == scope or
                    (branch and scope == tests + [inputs[0] if k == 1 else -inputs[0]]),
                    f"Input escapes its guard at slot {i}")
            if branch:
                require(steps[j-1]["activity"]["type"] == a["type"], error)
        guards.append(tests)
        grouped = "groups" in a
        require((resource is not None) == (effect == "ordered") and
                (not grouped or resource is not None), error)
        previous = None
        if resource is not None:
            require(name(resource) and groups_by_resource.setdefault(resource, grouped) == grouped, error)
            if grouped:
                groups = a["groups"]
                require(array(groups, 16) and groups and all(isinstance(g, str) and
                        re.fullmatch(r"[a-zA-Z_][a-zA-Z_0-9]{0,199}", g) for g in [resource, *groups])
                        and len(groups) == len(set(groups)), error)
                expected = sorted({tails[resource, g] for g in groups if (resource, g) in tails})
                ids = step["predecessors"]
                require(array(ids) and all(slot(j, i-1) for j in ids) and ids == expected,
                        f"Invalid group predecessors at slot {i}")
                for g in groups:
                    tails[resource, g] = i
            else:
                previous = tails.get((resource, None))
                tails[resource, None] = i
        require(("predecessors" in step) == grouped and type(step["previous"]) is type(previous)
                and step["previous"] == previous, f"Invalid previous slot at {i}")
    roots = plan["roots"]
    require(not guards[result] and array(roots) and all(slot(j, len(steps)) for j in roots)
            and roots == [result, *sorted(set(tails.values()) - {result})], "Invalid completion roots")
    return max(version, 2 if any(groups_by_resource.values()) else 1), literal_bytes


def source_index(sources):
    require(array(sources), "Invalid source list")
    files = {}
    for source in sources:
        path, text = source["path"], source["text"]
        require(name(path) and path not in files and isinstance(text, str), "Invalid or duplicate source")
        if "sha256" in source:
            require(hashlib.sha256(text.encode("utf-8")).hexdigest() == source["sha256"],
                    "Source hash does not match snapshot")
        units = text.encode("utf-16-le")
        # Compiler columns and JS string positions use UTF-16 code units.
        starts = offsets("I", [0])
        previous = 0
        for newline in re.finditer(r"\r\n|\n|\r", text):
            width = len(text[previous:newline.end()].encode("utf-16-le")) // 2
            starts.append(starts[-1] + width)
            previous = newline.end()
        files[path] = (units, starts)
    return files


def location(site, files):
    data, starts = files[site["file"]]
    start, length, line, column = (site[k] for k in ("start", "length", "line", "column"))
    require(all(type(n) is int for n in (start, length, line, column)) and
            start >= 0 and length > 0 and (start + length)*2 <= len(data) and
            line == bisect_right(starts, start) and column == start - starts[line-1] + 1,
            "Source range and coordinates disagree")
    for boundary in (start, start + length):
        require(boundary*2 == len(data) or not 0xdc <= data[boundary*2+1] <= 0xdf,
                "Source range splits a surrogate pair")


def sequence_slots(ops, steps, result, grouped):
    # A value defined before a suspension needs storage only if an emitted
    # operand still reads it. Literals reload on use. The original layout
    # tests every guard again and reads all three inputs at a selection.
    saved = {a["id"] for a in ops if a["form"] == "argument"}
    code = [a for a in ops if a["form"] not in ("constant", "argument")]
    last_call = 0

    def read(ref):
        if ref < last_call and steps[ref-1]["activity"]["form"] != "constant":
            saved.add(ref)

    i = 0
    while i < len(code):
        start, guards = code[i]["id"], code[i]["guards"]
        for guard in guards:
            read(abs(guard))
        before = last_call
        while True:
            a = code[i]
            for ref in a["inputs"]:
                read(ref)
            if a.get("effect", "pure") != "pure":
                last_call = a["id"]
            i += 1
            if not grouped or i == len(code) or code[i]["guards"] != guards:
                break
        if not grouped or len(guards) != 1 or i == len(code):
            continue
        join = code[i]
        if join["form"] != "select" or join["guards"] or join["inputs"][0] != abs(guards[0]):
            continue
        _, taken, skipped = join["inputs"]
        if guards[0] < 0:
            taken, skipped = skipped, taken
        if skipped < start or steps[skipped-1]["activity"]["form"] == "constant":
            # The skipped arm bypasses all suspensions in this guard run.
            if skipped < before:
                read(skipped)
            read(taken)
            i += 1
    read(result)
    return sorted(saved)


def independent_pair(plan, ops):
    if len(ops) != len(plan["steps"]) or len(ops) not in (4, 5) or plan["roots"] != [plan["result"]]:
        return False
    if any(a["guards"] or a["after"] or a["type"] != "int" for a in ops):
        return False
    result = ops[plan["result"]-1]
    if (result["form"] != "apply" or result.get("effect", "pure") != "pure" or
            result["name"] not in ("Add", "Sub", "Mul", "Less", "Div", "Mod") or
            len(result["inputs"]) != 2 or len(set(result["inputs"])) != 2):
        return False
    for i in result["inputs"]:
        read = ops[i-1]
        if (read.get("effect") != "read" or not read["name"].startswith("host.") or len(read["inputs"]) != 1):
            return False
        arg = ops[read["inputs"][0]-1]
        if arg["form"] != "argument" or arg["name"] != "Parameter":
            return False
    return True


def check_async(cil, plan, live, users):
    # Confirm reported dimensions from the graph, without repeating the
    # compiler's eligibility proof or charging for an observed invocation.
    sequence = cil["strategy"] == "async-sequence"
    frame = cil["strategy"] == "async-frame"
    pair = cil["strategy"] == "async-independent"
    require("sequenceLayout" not in cil or (sequence and cil["sequenceLayout"] == "guard-runs"),
            "Invalid saved-slot layout")
    require(pair == (cil["reason"] == "independent-int-pair"), "Invalid pair strategy")
    steps = plan["steps"]
    all_ops = [s["activity"] for s in steps]
    require((sequence or frame or pair) == any(a.get("effect", "pure") != "pure" for a in all_ops),
            "CIL calling convention disagrees with plan")
    if not (sequence or frame or pair):
        require("async" not in cil, "Unexpected asynchronous details")
        return
    if frame and "async" not in cil and cil["reason"] == "async-callback":
        return  # Original monad.inspect.v1, before sequence selection.
    details = cil["async"]
    ordered = [steps[i-1] for i in sorted(live)]
    ops = [s["activity"] for s in ordered]
    callbacks = [a for a in ops if a["name"].startswith("host.")]
    bindings = {a["name"] for a in all_ops if a["name"].startswith("host.")}
    arguments = sum(a["form"] == "argument" for a in all_ops)
    expected = dict(liveSlots=len(live), callbackSites=len(callbacks),
                    guardedSlots=sum(bool(a["guards"]) for a in ops),
                    guardEdges=sum(len(a["guards"]) for a in ops),
                    orderedEdges=sum(1 if s["previous"] else len(s.get("predecessors", [])) for s in ordered),
                    afterEdges=sum(len(a["after"]) for a in ops),
                    completionRoots=len(plan["roots"])-1,
                    joinSites=int(len(plan["roots"]) > 1) + sum(len(a["inputs"]) == 2 for a in ops)
                    + sum(len(a["after"]) > 1 for a in ops) + sum(bool(s.get("predecessors")) for s in ordered),
                    sharedInputs=sum(n > 1 for n in users),
                    objectArrayLength=arguments + len(bindings) if frame else 0,
                    slotArrayLength=len(steps)+1 if frame else 0,
                    lazyCellLimit=len(live) if frame else 0,
                    providerFields=len({a["name"] for a in callbacks}) if sequence else 0,
                    resumeSites=len(callbacks) if sequence else 0)
    for key, count in expected.items():
        require(type(details[key]) is int and details[key] == count, "Incorrect asynchronous count " + key)
    require(all(slot(details[key], 2**53-1) for key in ("analysisBudget", "guardBudget")),
            "Invalid asynchronous analysis limits")
    block, other = cil["blockingSlot"], details["independentSlot"]
    if pair:
        require(independent_pair(plan, ops), "Invalid independent pair")
    require((sequence or pair) == (block is None) and (not sequence or all(
        a["type"] == "int" and "groups" not in a and
        (not a["name"].startswith("host.") or a.get("effect", "pure") != "pure") for a in all_ops)),
        "Invalid asynchronous strategy or boundary")
    if cil["reason"] == "independent-admissions":
        require(frame and slot(other, block-1) and other in live and block in live,
                "Invalid independent operation")
    else:
        require(other is None, "Unexpected independent operation")
    saved = sequence_slots(ops, steps, plan["result"], "sequenceLayout" in cil) if sequence else []
    ids = details["savedSlots"]
    require(array(ids) and all(type(i) is int for i in ids) and ids == saved,
            "Incorrect saved asynchronous slots")


def check_cil(cil, plan):
    # Verify the explanation against the execution document. Keep the
    # compiler's optimization policy out of the viewer.
    steps = plan["steps"]
    size = len(steps)
    strategy = cil["strategy"]
    block = cil["blockingSlot"]
    hint = cil["inlineHint"]
    require(strategy in ("integer-stack", "integer-regions", "getter-frame", "async-frame", "async-sequence", "async-independent") and name(cil["reason"])
            and (block is None or slot(block, size)) and type(hint) is bool
            and (not hint or strategy == "integer-stack")
            and slot(cil["slots"], size) and cil["slots"] == size, "Invalid CIL decision")
    counts = [0]
    for step in steps:
        counts.append(1 + sum(counts[i] for i in step["activity"]["inputs"]))
    require(cil["expandedOccurrences"] == str(counts[plan["result"]]), "Incorrect expanded result size")
    live = set(plan["roots"])
    for step in reversed(steps):
        a = step["activity"]
        if a["id"] in live:
            live.update(a["inputs"], a["after"], map(abs, a["guards"]), step.get("predecessors", []))
            if step["previous"] is not None:
                live.add(step["previous"])
    shared = cil.get("sharedSlots", [])
    users = [0] * (size + 1)
    for i in live:
        for j in steps[i-1]["activity"]["inputs"]:
            users[j] += 1
    require(array(shared) and all(slot(i, size) and i in live and users[i] > 1 and
                                  steps[i-1]["activity"]["inputs"] for i in shared)
            and shared == sorted(set(shared)) and bool(shared) == (strategy == "integer-regions"),
            "Invalid shared CIL producers")
    unused = cil["unreachable"]
    require(array(unused) and all(slot(i, size) for i in unused)
            and unused == sorted(set(range(1, size + 1)) - live), "Incorrect unreachable slots")
    check_async(cil, plan, live, users)


def annotations(info, plan, files):
    steps, slots = plan["steps"], info["slots"]
    size = len(steps)
    require(array(slots) and len(slots) == size, "Incomplete source map")
    seen = set()
    for item in slots:
        i = item["id"]
        require(slot(i, size) and i not in seen and array(item["callSites"]), "Invalid source slot")
        seen.add(i)
        location(item["location"], files)
        for site in item["callSites"]:
            location(site, files)
    if "cil" in info:
        check_cil(info["cil"], plan)
    cpu = info["cpu"]
    require(name(cpu["strategy"]) and name(cpu["reason"]) and type(cpu["grainNanoseconds"]) is int
            and 0 <= cpu["grainNanoseconds"] < 2**53, "Invalid CPU decision")
    pair = [cpu["left"], cpu["right"]]
    if cpu["strategy"] == "adaptive-pair":
        require(all(slot(i, size) for i in pair) and pair == steps[plan["result"]-1]["activity"]["inputs"],
                "Invalid CPU pair")
    else:
        require(pair == [None, None], "Unexpected CPU operands")
    stream = info["stream"]
    if stream is None:
        return
    require("owned" not in stream or name(stream["owned"]), "Invalid owned method")
    require(stream["schema"] == "monad.stream.v1" and type(stream["invert"]) is bool and
            stream["method"] == info["name"] + "Stream" and stream["decisions"] == info["name"] + "Decisions" and
            ("owned" not in stream or stream["owned"] == info["name"] + "Owned") and
            (stream["ordering"], stream["lifetime"], stream["release"]) ==
            ("ordinal", "borrowed-during-call", "commit-or-drain"),
            "Invalid stream metadata")
    roles = [stream[k] for k in ("project","decide","tag","transform","payload","commit")]
    require(all(slot(i, size) for i in roles) and len(set(roles)) == 6 and
            stream["commit"] == plan["result"], "Invalid stream slots")
    project, decide, tag, transform, payload, commit = [steps[i-1]["activity"] for i in roles]
    require(size == 9 and project["inputs"] == [1] and decide["inputs"] == [project["id"]]
            and tag["form"] == "select" and tag["inputs"][0] == decide["id"]
            and transform["inputs"] == [1] and transform["guards"] == [tag["id"]]
            and payload["form"] == "select"
            and payload["inputs"] == [tag["id"], transform["id"], project["id"]]
            and commit["inputs"] == [tag["id"], payload["id"]]
            and decide["effect"] == commit["effect"] == "ordered"
            and decide["resource"] != commit["resource"], "Stream roles disagree with plan")
    hosts = (project, decide, transform, commit)
    require(len({a["name"] for a in hosts}) == 4 and all(a["form"] == "apply" and
            a["name"].startswith("host.") and a["name"][5:].strip() for a in hosts),
            "Expected distinct stream providers")
    arg = steps[0]["activity"]
    literals = [steps[i-1]["activity"] for i in tag["inputs"][1:]]
    require(arg["form"] == "argument" and all(a["form"] == "constant" for a in literals)
            and all(a["type"] == "int" for a in (decide, tag, commit, *literals))
            and all(a["type"] == "bytes" for a in (arg, project, transform, payload))
            and all(a.get("effect", "pure") == "pure" for a in (project, transform))
            and all(not a["guards"] for a in (project, decide, tag, payload, commit))
            and all(not s["activity"]["after"] and "groups" not in s["activity"] for s in steps),
            "Stream types or permissions disagree with plan")
    arms = [steps[i-1]["activity"]["literal"] for i in tag["inputs"][1:]]
    require(arms == ([0, 1] if stream["invert"] else [1, 0]), "Stream tag polarity disagrees with plan")
    bindings = stream["bindings"]
    require(array(bindings) and len(bindings) == 4, "Invalid stream bindings")
    for binding, role in zip(bindings, ("project","decide","transform","commit")):
        i = stream[role]
        a = steps[i-1]["activity"]
        require(type(binding["slot"]) is int and binding["slot"] == i and binding["operation"] == a["name"]
                and binding["resource"] == a.get("resource"), "Stream binding disagrees with plan")


def validate(data):
    inspected = data["schema"] == "monad.inspect.v1"
    doc = data["document"] if inspected else data
    entries = doc["exports"]
    require(doc["schema"] in VERSIONS and array(entries, 64) and entries, "Unsupported plan or exports")
    plans, version, total_bytes = {}, 1, 0
    for entry in entries:
        key = entry["name"]
        require(name(key) and key not in plans, "Invalid or duplicate export")
        plans[key] = entry["plan"]
        required, size = check_plan(entry["plan"])
        version = max(version, required)
        total_bytes += size
    require(total_bytes <= 8 << 20, "Constants exceed 8 MiB across definitions")
    require(doc["schema"] == VERSIONS[version - 1],
            "Schema disagrees with operations, receiver groups or literal constants")
    if inspected:
        if "planSha256" in data:
            # The CLI emits PlanDocument.Write in its original property order.
            # Restore its LF indentation without the CLI's final console newline.
            encoded = json.dumps(doc, indent=2, ensure_ascii=False, allow_nan=False).encode("utf-8")
            require(hashlib.sha256(encoded).hexdigest() == data["planSha256"], "Inspection plan hash mismatch")
        files = source_index(data["sources"])
        require(array(data["exports"], 64), "Invalid export metadata")
        for info in data["exports"]:
            annotations(info, plans.pop(info["name"]), files)
        require(not plans, "Missing export metadata")


def check_trace(data, trace):
    """Bind one capture to a verified stream specialization before rendering."""
    require(data["schema"] == "monad.inspect.v1" and "planSha256" in data,
            "Trace overlay needs an inspection with planSha256")
    require(trace["schema"] == "monad.stream.trace.v1" and trace["planSha256"] == data["planSha256"],
            "Trace schema or plan hash mismatch")
    stream = next((e["stream"] for e in data["exports"] if e["name"] == trace["export"]), None)
    require(stream is not None, "Trace export does not match a stream specialization")
    stages = {"input": 1, **{k: stream[k] for k in ("project", "decide", "transform", "commit")}}
    events, limit, truncated = trace["events"], trace["limit"], trace["truncated"]
    require(slot(limit, 65536) and array(events, limit) and type(truncated) is bool
            and (not truncated or len(events) == limit), "Invalid trace limit or prefix")
    numbers = ("sequence", "ordinal", "slot", "nanoseconds", "thread", "bytes", "reservedBytes")
    fields = {"stage", "phase", *numbers}
    previous = 0
    admitted = 0
    active = {}
    for seq, event in enumerate(events, 1):
        error = f"Invalid stream event {seq}"
        require(type(event) is dict and set(event) == fields and all(
            type(event[k]) is int and 0 <= event[k] < 2**53 for k in numbers), error)
        stage, phase, ordinal = event["stage"], event["phase"], event["ordinal"]
        require(event["sequence"] == seq and event["thread"] > 0 and event["nanoseconds"] >= previous
                and stages.get(stage) == event["slot"], error)
        previous = event["nanoseconds"]
        if stage == "input" and phase == "admit":
            require(ordinal == admitted, error)
            active[ordinal] = (event, {})
            admitted += 1
            continue
        require(ordinal in active, error)
        admission, state = active[ordinal]
        if stage == "input":
            require(phase == "release" and "start" not in state.values(), error)
            require(all(event[k] == admission[k] for k in ("bytes", "reservedBytes")), error)
            del active[ordinal]
        elif phase in ("start", "skip"):
            require(stage not in state and (phase == "start" or stage == "transform"), error)
            if stage == "commit":
                require(state.get("transform") in ("ok", "skip"), error)
            elif stage != "project":
                parent = "project" if stage == "decide" else "decide"
                require(state.get(parent) == "ok", error)
            state[stage] = phase
        else:
            require(phase in ("ok", "failed", "canceled") and state.get(stage) == "start", error)
            state[stage] = phase
    require(truncated or not active, "Missing releases in complete trace")


def build(source, target, trace_path=None):
    require(source.stat().st_size <= 16 * 1024 * 1024, "Input exceeds 16 MiB")
    require(target.suffix.lower() == ".html" and target.resolve() not in
            (source.resolve(), (HERE / "page.html").resolve()), "Choose another .html output")
    data = json.loads(source.read_text(encoding="utf-8-sig"), object_pairs_hook=unique)
    validate(data)
    trace = None
    if trace_path:
        require(trace_path.resolve() != target.resolve() and trace_path.stat().st_size <= 32 * 1024 * 1024,
                "Choose a separate trace file up to 32 MiB")
        trace = json.loads(trace_path.read_text(encoding="utf-8-sig"), object_pairs_hook=unique)
        check_trace(data, trace)
    docs = {"plan": data, "trace": trace}
    def payload(match):
        return json.dumps(docs[match[1]], allow_nan=False, separators=(",", ":")).replace("<", r"\u003c")
    page = (HERE / "page.html").read_text(encoding="utf-8")
    for file in ("style.css", "viewer.js", "trace.js"):
        page = page.replace("{{" + file + "}}", (HERE / file).read_text(encoding="utf-8"))
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text(re.sub(r"{{(plan|trace)}}", payload, page), encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("--trace", type=Path, help="Measured monad.stream.trace.v1 for this inspection")
    parser.add_argument("-o", "--output", type=Path, default=Path("tmp/view.html"))
    args = parser.parse_args()
    try:
        build(args.source, args.output, args.trace)
    except (OSError, KeyError, ValueError, IndexError, TypeError, RecursionError) as exc:
        parser.error(f"Could not build viewer ({str(exc)[:160]})")
    print(f"Built {args.output}")
