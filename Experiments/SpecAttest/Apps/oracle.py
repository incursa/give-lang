# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check observed event sequences independently of the scheduler and elapsed time."""

import math

KINDS = {"start", "ok", "failed", "cancel-request", "canceled", "skipped", "blocked", "publish", "drain"}
TERMINAL = {"ok", "failed", "canceled", "skipped", "blocked"}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def integer(value):
    return type(value) is int and -(2**31) <= value < 2**31


def verify(case, report):
    require(isinstance(report, dict) and {"result", "success", "events"} <= report.keys(), "missing report fields")
    result = report["result"]
    require((result is None or integer(result)) and result == case.result,
            f"expected result {case.result}, received {result!r}")
    success = case.result is not None and None not in case.reads.values()
    require(report["success"] is success, "incorrect success")
    events = report["events"]
    require(isinstance(events, list) and events, "empty event log")
    starts, ends, requests, by_resource = {}, {}, {}, {}
    failures, publications, drains = [], [], []
    for index, event in enumerate(events):
        require(isinstance(event, dict), f"event {index} must be an object")
        require({"resource", "value", "error"} <= event.keys(), f"incomplete event {index}")
        kind, node = event.get("kind"), event.get("id")
        resource, value = event.get("resource"), event.get("value")
        require(kind in KINDS and isinstance(node, str), f"invalid event {index}")
        require(value is None or integer(value), f"invalid value at {index}")
        ms = event.get("ms")
        require(type(ms) in (int, float) and math.isfinite(ms), f"invalid ms at {index}")
        if kind == "drain":
            require(value == result, "drain result mismatch")
            drains.append(index)
            continue
        if kind == "publish":
            require(node in ends and ends[node][1:] == ("ok", result) and resource in case.writes
                    and by_resource[resource] == node, "publication without successful output")
            publications.append((index, value))
            continue
        require(node and node not in ends, f"duplicate/late event for {node}")
        if resource is not None and kind not in ("skipped", "blocked"):
            require(isinstance(resource, str) and resource, f"invalid resource at {index}")
            require(by_resource.setdefault(resource, node) == node, f"multiple attempts on {resource}")
        if kind == "start":
            require(node not in starts, f"duplicate start for {node}")
            starts[node] = index
        elif kind == "cancel-request":
            require(node in starts and node not in requests, f"invalid cancellation for {node}")
            requests[node] = index
        elif kind in TERMINAL:
            if kind in ("blocked", "skipped"):
                require(node not in starts, f"{kind} node attempted: {node}")
            else:
                require(node in starts, f"settlement without start for {node}")
                require(events[starts[node]]["resource"] == resource, f"resource changed for {node}")
            require((kind == "ok") == (value is not None), f"invalid settlement value for {node}")
            if kind == "failed":
                require(isinstance(event.get("error"), str) and event["error"], f"missing failure reason: {node}")
                failures.append((node, event["error"]))
            ends[node] = (index, kind, value)

    require(drains == [len(events) - 1], "expected a single final drain")
    require(starts.keys() <= ends.keys(), "drain with outstanding work")
    require([v for _, v in publications] == ([] if result is None else [result]), "missing or phantom publication")
    expected = {**case.reads, **case.writes}
    require(by_resource.keys() == expected.keys(), f"expected attempts {list(expected)}, got {list(by_resource)}")
    require(len(set(by_resource.values())) == len(by_resource), "one node attributed to multiple resources")
    for resource, wanted in expected.items():
        node = by_resource[resource]
        require(node in ends, f"no settlement for {resource}")
        _, kind, value = ends[node]
        if resource == "remote" and case.cancel == "canceled":
            require(kind == "canceled", "remote cancellation did not settle")
        elif wanted is None:
            require(kind == "failed", f"missing injected failure for {resource}")
        else:
            require(kind == "ok" and value == wanted, f"expected {resource}={wanted}, got {kind} {value}")

    if case.error:
        require(len(failures) == 1 and failures[0][1] == case.error, f"expected only {case.error!r}, got {failures}")
    else:
        wanted_failures = [by_resource[k] for k, v in case.reads.items() if v is None]
        require(failures == [(node, "injected") for node in wanted_failures], f"unexpected failures: {failures}")

    def start(resource):
        return starts[by_resource[resource]]

    def done(resource):
        return ends[by_resource[resource]][0]

    if case.app == "calculator" and case.writes:
        require(max(map(done, case.reads)) < start("answer"), "premature answer")
    if "number" in case.reads and case.writes:
        require(done("number") < start("total"), "premature total")
    if case.app == "shared-quote":
        require(done("units") < start("total"), "price before units")
        if case.reads["units"] < 10:
            require(publications[0][0] < done("review"), "local price waited for review")
        else:
            require(done("remote") < start("total"), "bulk price before rate")
        if "recorded" in case.writes:
            require(max(done("review"), done("remote")) < start("recorded"), "premature review write")
    if case.cancel:
        remote = by_resource["remote"]
        decision = "review" if case.app == "shared-quote" else "number"
        require(set(requests) == {remote} and done(decision) < requests[remote] < done("remote"),
                "missing, extra or premature cancellation request")
        if case.cancel == "ignored":
            require(publications[0][0] < done("remote"), "ignored provider delayed publication")
    else:
        require(not requests, "unexpected cancellation request")
    for node, (_, kind, _) in ends.items():
        if kind == "canceled":
            require(case.cancel and node == by_resource["remote"] and node in requests, f"unexpected cancellation: {node}")

    if case.app in ("quote", "shared") and not case.cancel and case.writes:
        require(done("remote") < start("total"), "required read settled too late")
    if case.app == "ordinary":
        require(publications[0][0] < done("remote"), "ordinary independent read delayed publication")
    if case.app == "dashboard":
        require(max(start("standard"), start("express")) < min(done("standard"), done("express")),
                "dashboard reads did not overlap")
    if case.app == "dashboard-serial" and "express" in expected:
        require(done("standardamount") < start("express"), "express started before standard write settled")
    if case.app in ("dashboard", "dashboard-serial"):
        for resource in ("standard", "express"):
            if resource + "amount" in case.writes:
                require(done(resource) < start(resource + "amount"), f"premature {resource} write")
        if "total" in case.writes:
            require(max(done("standardamount"), done("expressamount")) < start("total"), "premature total")
