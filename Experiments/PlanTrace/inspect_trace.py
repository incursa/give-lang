# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Offline join of one callback trace with plan and source metadata."""
import json
import sys


def check(condition, reason="invalid metadata"):
    if not condition:
        raise ValueError(reason)


def unique(pairs):
    result = dict(pairs)
    check(len(pairs) == len(result), "duplicate JSON property")
    return result


def load(path):
    with open(path, encoding="utf-8") as stream:
        return json.load(stream, object_pairs_hook=unique)


def same(a, b):
    # Python considers True equal to 1, including in nested dependency lists.
    return json.dumps(a, sort_keys=True) == json.dumps(b, sort_keys=True)


def named(items):
    check(type(items) is list)
    result = {item["name"]: item for item in items}
    check(len(items) == len(result) and all(n.isidentifier() for n in result))
    return result


def identifier(value):
    return type(value) is str and value.isascii() and value.isidentifier() and len(value) <= 200


def verify_export(p, f, grouped_document):
    graph, imports = f["graph"], named(f["clrImports"])
    steps, nodes = p["steps"], graph["nodes"]
    check(type(steps) is list and type(nodes) is list and 1 <= len(steps) == len(nodes) <= 256)
    calls, last, modes, access = {}, {}, {}, []
    for i, (step, node) in enumerate(zip(steps, nodes), 1):
        op = node["op"]
        check(type(node["id"]) is int and node["id"] == i and op.isidentifier())
        check(node["kind"] in ("int", "text", "lines", "bytes"))
        for field in ("inputs", "guards", "after"):
            ids = node[field]
            check(type(ids) is list and all(type(k) is int and 0 < (abs(k) if field == "guards" else k) < i for k in ids))
        activity = {k: node[k] for k in ("id", "inputs", "guards", "after", "literal")}
        form = {"Parameter": "argument", "Const": "constant", "Select": "select"}.get(op, "apply")
        activity.update(name=op, form=form, type=node["kind"], effect="pure", resource=None)
        expected = {"activity": activity, "previous": None}
        if op == "ClrCall":
            name, loc = node["resource"], node["location"]
            imp = imports[name]
            effect, resource = imp["effect"], imp.get("resource")
            check(effect in ("ordered", "read", "pure") and imp["output"] == node["kind"])
            predecessors = []
            if effect == "ordered":
                check(identifier(resource))
                grouped = "groups" in imp
                check(modes.setdefault(resource, grouped) == grouped, "mixed resource modes")
                if grouped:
                    groups = imp["groups"]
                    check(type(groups) is list and 1 <= len(groups) <= 16 and
                          all(map(identifier, groups)) and len(set(groups)) == len(groups), "invalid groups")
                    keys = [(resource, group) for group in groups]
                    predecessors = sorted({last[key] for key in keys if key in last})
                    for key in keys:
                        last[key] = i
                    activity["groups"] = groups
                    expected["predecessors"] = predecessors
                    access.append(dict(id=i, resource=resource, groups=groups, predecessors=predecessors))
                else:
                    key = resource, None
                    if key in last:
                        expected["previous"] = last[key]
                        predecessors = [last[key]]
                    last[key] = i
            else:
                check(resource is None and "groups" not in imp)
            check(loc["file"] and loc["file"].isprintable() and
                  all(type(loc[k]) is int and loc[k] > 0 for k in ("line", "column")))
            activity.update(name="host." + name, effect=effect, resource=resource)
            calls[i] = (name, loc, activity, predecessors)
        check(same(step, expected), f"plan/API mismatch at slot {i}")

    result = p["result"]
    check(type(result) is int and 1 <= result <= len(nodes) and same(result, graph["result"]))
    check(not nodes[result - 1]["guards"])
    roots = [result, *sorted(set(last.values()) - {result})]
    check(same(p["roots"], roots), "wrong plan roots")
    # Legacy v1 API files predate both fields. Current documents carry both.
    if grouped_document or "access" in f or "roots" in f:
        check(same(f.get("roots"), roots), "wrong API roots")
        check(same(f.get("access"), access), "wrong API access")
    return calls, roots, bool(access)


def callbacks(plan, api, export):
    plans, exports = named(plan["exports"]), named(api["exports"])
    check(export in plans and plans.keys() == exports.keys() and len(plans) <= 64, "export mismatch")
    grouped = plan["schema"] == "monad.computation.v2"
    version = "v2" if grouped else "v1"
    check(plan["schema"] == "monad.computation." + version and
          api["schema"] == "monadsharp.library." + version, "wrong schema")
    verified = {name: verify_export(item["plan"], exports[name], grouped) for name, item in plans.items()}
    check(grouped == any(shared for _, _, shared in verified.values()), "wrong schema for groups")
    calls, roots, _ = verified[export]
    return calls, roots


def inspect(plan, api, trace, export):
    calls, roots = callbacks(plan, api, export)
    check(set(trace) == {"status", "events"} and trace["status"] in ("ok", "failed", "eof"), "invalid trace")
    check(type(trace["events"]) is list, "invalid events")
    started, ended = {}, {}
    for index, event in enumerate(trace["events"], 1):
        check(set(event) == {"export", "slot", "sequence", "import", "phase"}, "invalid event fields")
        slot, phase = event["slot"], event["phase"]
        check(type(event["sequence"]) is int and event["sequence"] == index, f"bad sequence at event {index}")
        check(type(slot) is int and slot in calls and event["export"] == export and
              calls[slot][0] == event["import"], f"unknown callback at event {index}")
        if phase == "start":
            check(slot not in started, f"repeated start at slot {slot}")
            started[slot] = index
        else:
            check(phase in ("ok", "failed", "canceled") and slot in started and slot not in ended,
                  f"invalid completion at event {index}")
            ended[slot] = phase, index
    check(started.keys() == ended.keys(), "unfinished callback")
    check(trace["status"] != "ok" or all(phase == "ok" for phase, _ in ended.values()), "inconsistent status")

    # An absent guarded call may have skipped. Its ordering obligations still
    # flow through it, even when a skipped joint operation links two groups.
    # Build the nearest observed or unconditional obligations once per slot.
    required = {}
    for slot, (_, _, activity, predecessors) in calls.items():
        earlier = {item for prior in predecessors for item in required[prior]}
        if slot in started:
            for prior in sorted(earlier):
                check(prior in ended and ended[prior][0] == "ok" and ended[prior][1] < started[slot],
                      f"slot {slot} started without successful predecessor {prior}")
        required[slot] = earlier if slot not in started and activity["guards"] else {slot}
    if trace["status"] == "ok":
        for root in roots:
            for slot in required.get(root, ()):
                check(slot in ended, f"missing successful root callback {slot}")

    print(f"{export}  status={trace['status']}  observed={len(started)}/{len(calls)}  artifact identity unverified")
    for slot, (name, loc, activity, predecessors) in calls.items():
        if "groups" in activity:
            groups = ",".join(activity["groups"])
            prior = ",".join(map(str, predecessors)) or "-"
            relation = f"ordered {activity['resource']} groups={groups} predecessors={prior}"
        elif activity["resource"]:
            relation = f"ordered {activity['resource']} previous={predecessors[0] if predecessors else '-'}"
        else:
            relation = f"independent {activity['effect']}"
        state = "not observed"
        if slot in started:
            phase, end = ended[slot]
            state = f"start={started[slot]} {phase}={end}"
        print(f"{slot:3} {name:<12} {relation:<32} {loc['file']}:{loc['line']}:{loc['column']}  {state}")


if __name__ == "__main__":
    if len(sys.argv) not in (4, 5):
        sys.exit("usage: inspect_trace.py PLAN.json api.json TRACE.json [EXPORT]")
    try:
        inspect(*(load(path) for path in sys.argv[1:4]), sys.argv[4] if len(sys.argv) == 5 else "Meet")
    except (OSError, LookupError, TypeError, AttributeError, RecursionError, ValueError) as error:
        sys.exit(str(error) if type(error) is ValueError else "invalid or unreadable input")
