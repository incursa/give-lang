"""Independent expectations for one repeated two-output build history."""
from collections import Counter
from dataclasses import dataclass

FILES = ("high", "low", "tens", "ones", "result")
ALL = ("split", "tens", "ones", "result")
SPLIT = ("split",)
DEPS = {"split": (), "tens": ("split",), "ones": ("split",), "result": ("tens", "ones")}


@dataclass(frozen=True)
class Expected:
    disk: tuple  # Exact integer contents in FILES order. None means absent.
    actions: tuple = ()
    fault: str = ""


# Independent of the command arithmetic, Ninja logs and observed traces.
CASES = {
    "cold-fault": Expected((1, None, None, None, None), SPLIT, "high"),
    "cold-retry": Expected((1, 2, 10, 2, 12), ALL),
    "noop": Expected((1, 2, 10, 2, 12)),
    "low-only": Expected((1, 3, 10, 3, 13), ("split", "ones", "result")),
    "high-only": Expected((2, 3, 20, 3, 23), ("split", "tens", "result")),
    "spelling": Expected((2, 3, 20, 3, 23), SPLIT),
    "restat-noop": Expected((2, 3, 20, 3, 23)),
    "mixed-fault": Expected((4, 3, 20, 3, 23), SPLIT, "high"),
    "mixed-retry": Expected((4, 5, 40, 5, 45), ALL),
    "mixed-noop": Expected((4, 5, 40, 5, 45)),
    "pair-fault": Expected((6, 7, 40, 5, 45), SPLIT, "low"),
    "pair-retry": Expected((6, 7, 60, 7, 67), ALL),
    "pair-noop": Expected((6, 7, 60, 7, 67)),
    "both": Expected((8, 9, 80, 9, 89), ALL),
    "final-noop": Expected((8, 9, 80, 9, 89)),
}


def verify(name, jobs, code, events, before, after, logged):
    case = CASES[name]
    if code != int(bool(case.fault)):
        raise ValueError(f"{name} unexpected process exit {code}")

    # One snapshot entry per existing file, containing (bytes, inode, mtime_ns).
    wanted = {k: f"{v}\n".encode("ascii") for k, v in zip(FILES, case.disk) if v is not None}
    if {k: value[0] for k, value in after.items()} != wanted:
        raise ValueError(f"{name} wrong disk contents")
    changed = {k for k in FILES if before.get(k, (None,))[0] != wanted.get(k)}
    for k in FILES:
        if k not in changed and before.get(k) != after.get(k):
            raise ValueError(f"{name} unexpected rewrite of {k}")

    # Each action has an exact local protocol. Independent consumers can interleave.
    pending = {}
    expected_log = []
    for action in case.actions:
        outputs = ("high", "low") if action == "split" else (action,)
        sequence = [(action, "start")]
        for output in outputs:
            sequence.append((action, "wrote" if output in changed else "kept", output))
            if output == case.fault:
                sequence.append((action, "fault", output))
                break
        else:
            sequence.append((action, "done"))
            expected_log.extend(outputs)
        pending[action] = sequence

    active, done = set(), set()
    peak = 0
    for event in events:
        action = event[0] if event else None
        if not pending.get(action) or pending[action].pop(0) != tuple(event):
            raise ValueError(f"{name} unexpected event {event}")
        if event[1] == "start":
            required = set(DEPS[action]).intersection(pending)
            if not required <= done or len(active) >= jobs:
                raise ValueError(f"{name} invalid admission of {action}")
            active.add(action)
            peak = max(peak, len(active))
        elif event[1] in ("done", "fault"):
            active.remove(action)
            if event[1] == "done":
                done.add(action)
    if any(pending.values()) or active:
        raise ValueError(f"{name} incomplete trace")
    if Counter(logged) != Counter(expected_log):
        raise ValueError(f"{name} log records do not match successful outputs")
    return peak
