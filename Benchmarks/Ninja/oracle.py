"""Finite independent oracle. No imports from the generator, commands or Ninja."""
from dataclasses import dataclass

DEPS = {"common": (), "left": ("common",), "right": ("common",), "total": ("left", "right")}


@dataclass(frozen=True)
class Expected:
    name: str
    # Canonical output vector in common / left / right / total order.
    outputs: tuple
    published: tuple = ()
    unchanged: tuple = ()
    failed: tuple = ()


ALL = tuple(DEPS)
SCENARIOS = (
    Expected("clean", (5, 7, 15, 22), ALL),
    Expected("noop", (5, 7, 15, 22)),
    Expected("left-change", (5, 9, 15, 24), ("left", "total")),
    Expected("shared-change", (7, 11, 21, 32), ALL),
    Expected("restat", (7, 11, 21, 32), unchanged=("common",)),
    Expected("restat-noop", (7, 11, 21, 32)),
    Expected("failure", (7, 11, 21, 32), failed=("right",)),
    Expected("retry", (7, 11, 28, 39), ("right", "total")),
    Expected("final-noop", (7, 11, 28, 39)),
)


def verify(case, jobs, code, events, before, after):
    expected = {name: state for state in ("published", "unchanged", "failed")
                for name in getattr(case, state)}
    if code != int(bool(case.failed)):
        raise ValueError(f"{case.name} unexpected exit {code}")

    running, finished = set(), set()
    peak = 0
    for name, state in events:
        if name not in expected or name in finished:
            raise ValueError(f"{case.name} unexpected action {name}")
        if state == "start":
            pending = set(DEPS[name]).intersection(expected) - finished
            if pending or name in running or len(running) >= jobs:
                raise ValueError(f"{case.name} invalid admission {name}")
            running.add(name)
            peak = max(peak, len(running))
        elif name in running and state == expected[name]:
            running.remove(name)
            finished.add(name)
        else:
            raise ValueError(f"{case.name} invalid completion {name} {state}")
    if running or finished != set(expected):
        raise ValueError(f"{case.name} incomplete work {events}")

    for name, value in zip(DEPS, case.outputs):
        if name not in after or after[name][0] != f"{value}\n".encode("ascii"):
            raise ValueError(f"{case.name} wrong output {name}")
        if name not in case.published and before.get(name) != after[name]:
            raise ValueError(f"{case.name} unexpected rewrite of {name}")
    return peak
