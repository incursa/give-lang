# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Independent expectations for the scheduling samples, using event order only."""

from dataclasses import dataclass
from typing import Optional


@dataclass(frozen=True)
class Probe:
    group: int
    name: str
    app: str
    limit: Optional[int]
    peak: int
    result: Optional[int]
    reads: dict
    fault: Optional[str] = None
    release: Optional[str] = None

    def options(self):
        args = [] if self.limit is None else ["--max-reads", str(self.limit)]
        if "number" in self.reads and self.reads["number"] != 4:
            args.append(f'number={self.reads["number"]}')
        if self.release == "ignored":
            args.extend(["--ignore-cancel", "remote"])
        if self.fault:
            args.extend(["--fail", self.fault])
        return args


def probes():
    prices = dict(flight=300, hotel=180, car=70)
    for limit in (1, 2, 3):
        yield Probe(1, f"trip_{limit}", "trip", limit, limit, 550, prices)
        yield Probe(2, f"serial_{limit}", "trip-serial", limit, 1, 550, prices)
        yield Probe(2, f"trip_fault_{limit}", "trip", limit, limit, None, prices, "flight")
        yield Probe(2, f"serial_fault_{limit}", "trip-serial", limit, 1, None, {"flight": 300}, "flight")
    yield Probe(1, "default", "trip", None, 3, 550, prices)
    yield Probe(1, "upper_bound", "trip", 256, 3, 550, prices)
    yield Probe(1, "immediate", "immediate", 1, 1, 7, dict(waiting=2, fast=7))

    retail, bulk = dict(number=4, remote=8), dict(number=10, remote=8)
    yield Probe(3, "queued", "slow-quote", 1, 1, 48, {"number": 4}, release="queued")
    yield Probe(3, "active", "slow-quote", 2, 2, 108, dict(number=9, remote=8), release="active")
    yield Probe(3, "ignored_fault", "slow-quote", 3, 2, 48, retail, "remote", "ignored")
    yield Probe(3, "queued_required", "slow-quote", 1, 1, 90, bulk)
    yield Probe(3, "active_required", "slow-quote", 2, 2, 90, bulk)
    yield Probe(3, "required_fault", "slow-quote", 1, 1, None, bulk, "remote")
    yield Probe(4, "timer_opt_out", "fixed", 1, 1, 48, retail)
    yield Probe(4, "ordinary_provider", "external", 1, 1, 48, retail)


def require(condition, message):
    if not condition:
        raise ValueError(message)


def verify(case, package, report):
    """Join each event to its compiled site so missing and phantom attempts are visible."""
    graph = package["graph"]
    nodes = {n["id"]: n for n in graph["nodes"]}
    output = graph["outputs"]["result"]
    delayed = {i["name"] for i in package["manifest"]["inputs"] if i["delayMs"] > 0}
    result = report["result"]
    require(result == case.result and (result is None or type(result) is int), "wrong scalar result")
    require(report["success"] is (case.fault is None), "incorrect whole-program success")
    events = report["events"]
    require(isinstance(events, list) and events, "empty event log")
    active, started, ended = set(), {}, {}
    attempts, terminal, requests, failures = {}, {}, {}, []
    peak, publications = 0, []
    for position, event in enumerate(events):
        kind, site, resource = event["kind"], event["id"], event["resource"]
        value, error = event["value"], event["error"]
        require(value is None or type(value) is int, "noninteger value")
        if kind == "drain":
            require(position == len(events) - 1 and value == result and site == output, "invalid drain")
            continue
        require(site in nodes and nodes[site]["resource"] == resource, f"unknown or renamed site {site}")
        if kind == "publish":
            require(site == output and ended.get(site) == "ok" and result is not None and value == result,
                    "premature or incorrect publication")
            publications.append(position)
            continue
        require(site not in ended, f"event after settlement at {site}")
        if kind == "start":
            require(site not in started, f"duplicate start at {site}")
            started[site] = position
            if resource is not None:
                require(resource not in attempts, f"repeated attempt on {resource}")
                attempts[resource] = position
            if resource in delayed:
                active.add(site)
                peak = max(peak, len(active))
                require(case.limit is None or len(active) <= case.limit, "read limit exceeded")
            continue
        if kind == "cancel-request":
            require(site in active and resource not in requests, "invalid stop request")
            requests[resource] = position
            continue

        queued = resource == "remote" and case.release == "queued"
        if kind in ("skipped", "blocked") or queued:
            require(site not in started, f"unexpected attempt at {site}")
        else:
            require(site in started, f"missing start at {site}")
        require(kind in ("skipped", "blocked", "failed", "ok", "canceled"), f"unknown kind {kind}")
        require((kind == "ok") == (value is not None), f"invalid terminal value at {site}")
        if kind == "failed":
            require(error == "injected" and resource == case.fault, f"unexpected failure at {site}")
            failures.append(resource)
        if kind == "canceled":
            require(resource == "remote" and case.release in ("active", "queued"), "unexpected cancellation")
            if queued:
                require(error == "unused before start", "wrong queue outcome")
        active.discard(site)
        ended[site] = kind
        if resource is not None:
            require(resource not in terminal, f"duplicate terminal resource {resource}")
            terminal[resource] = (position, kind, value)

    require(events[-1]["kind"] == "drain" and not active and ended.keys() == nodes.keys(), "incomplete drain")
    require(peak == case.peak, f"expected peak {case.peak}, got {peak}")
    require(failures == ([] if case.fault is None else [case.fault]), "missing failure")
    require(len(publications) == int(result is not None), "publication count")
    require(set(requests) == ({"remote"} if case.release in ("active", "ignored") else set()), "stop requests")
    if result is None:
        require(terminal["total"][1] == "blocked", "failed input did not block total")
    wanted = dict(case.reads)
    if result is not None:
        wanted["total"] = result
    require(attempts.keys() == wanted.keys(), f"expected attempts {list(wanted)}, got {list(attempts)}")
    for name, value in wanted.items():
        expected = ("ok", value)
        if name == case.fault:
            expected = ("failed", None)
        elif name == "remote" and case.release == "active":
            expected = ("canceled", None)
        require(terminal[name][1:] == expected, f"wrong outcome for {name}")

    def done(name):
        return terminal[name][0]

    if case.app.startswith("trip"):
        if result is not None:
            require(max(map(done, case.reads)) < attempts["total"], "write before all prices")
        if case.app == "trip-serial":
            if case.fault:
                require(all(terminal[n][1] == "blocked" for n in ("hotel", "car", "total")), "serial leak")
            else:
                require(done("flight") < attempts["hotel"] and done("hotel") < attempts["car"], "serial order")
    elif case.app == "immediate":
        require(attempts["waiting"] < attempts["fast"] < done("fast") < attempts["total"]
                and publications[0] < done("waiting"), "immediate work waited for capacity")
    else:
        if result is not None:
            require(done("number") < attempts["total"], "write before decision")
        if case.release == "queued":
            require(terminal["remote"][1] == "canceled" and done("number") < done("remote"), "queue release")
        if requests:
            require(done("number") < requests["remote"] < done("remote"), "premature stop request")
        if case.release == "ignored":
            require(publications[0] < done("remote"), "ignored cancellation delayed publication")
        if case.reads["number"] >= 10 and result is not None:
            require(done("remote") < attempts["total"], "missing remote dependency")
    outcomes = ", ".join(f"{name} {state}" for name, (_, state, _) in terminal.items())
    return f"Peak delayed reads {peak}, result {result}. {outcomes}. Stop requests {len(requests)}."
