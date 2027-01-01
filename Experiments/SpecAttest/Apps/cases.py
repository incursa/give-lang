# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Literal outcomes for small apps. None in reads denotes an injected failure."""

from dataclasses import dataclass
from typing import Optional


@dataclass(frozen=True)
class Case:
    rule: int
    name: str
    app: str
    args: tuple
    result: Optional[int]
    reads: dict
    writes: dict
    error: Optional[str] = None
    cancel: Optional[str] = None


def cases():
    # Do not use Python // or % as the oracle for negative operands.
    minimum, maximum = -2147483648, 2147483647
    for name, left, op, right, expected in [
        ("default", 6, 3, 7, 42),
        ("sum", 6, 1, 7, 13),
        ("difference", 6, 2, 7, -1),
        ("quotient", 6, 4, 7, 0),
        ("remainder", 6, 5, 7, 6),
        ("wrap_add", maximum, 1, 1, minimum),
        ("wrap_sub", minimum, 2, 1, maximum),
        ("wrap_mul", maximum, 3, 2, -2),
        ("negative_div", -7, 4, 3, -2),
        ("negative_mod", -7, 5, 3, -1),
        ("negative_divisor", 7, 4, -3, -2),
        ("positive_remainder", 7, 5, -3, 1),
        ("min_div", minimum, 4, -1, minimum),
        ("min_mod", minimum, 5, -1, 0),
        ("dormant_zero", 7, 1, 0, 7),
        ("zero_div", 7, 4, 0, "division by zero"),
        ("zero_mod", 7, 5, 0, "division by zero"),
        ("bad_low", 7, 0, 2, "explicit"),
        ("bad_high", 7, 6, 2, "explicit"),
    ]:
        reads = dict(left=left, op=op, right=right)
        args = () if name == "default" else tuple(f"{k}={v}" for k, v in reads.items())
        if isinstance(expected, int):
            yield Case(2, name, "calculator", args, expected, reads, {"answer": expected})
        else:
            yield Case(3, name, "calculator", args, None, reads, {}, expected)

    for name, number, expected, cancel in [
        ("default_quote", 4, 48, "canceled"),
        ("below_threshold", 9, 108, "canceled"),
        ("at_threshold", 10, 90, None),
        ("above_threshold", 11, 99, None),
        ("ignored", 4, 48, "ignored"),
    ]:
        args = () if number == 4 else (f"number={number}",)
        if cancel == "ignored":
            args = ("--ignore-cancel", "remote")
        yield Case(4 if cancel else 5, name, "quote", args, expected,
                   dict(number=number, remote=8), {"total": expected}, cancel=cancel)
    yield Case(4, "ignored_failure", "quote", ("--ignore-cancel", "remote", "--fail", "remote"),
               48, dict(number=4, remote=None), {"total": 48}, cancel="ignored")
    yield Case(5, "required_fault", "quote", ("number=10", "--fail", "remote"), None,
               dict(number=10, remote=None), {})

    # The reviewer may still need the supplier rate after the price publishes.
    yield Case(4, "release_last", "shared-quote", ("review=0",), 48,
               dict(units=4, remote=8, review=0), {"total": 48}, cancel="canceled")
    yield Case(5, "retain_review", "shared-quote", (), 48,
               dict(units=4, remote=8, review=1), dict(total=48, recorded=9))
    yield Case(5, "retain_bulk", "shared-quote", ("units=10", "review=0"), 90,
               dict(units=10, remote=8, review=0), {"total": 90})
    yield Case(5, "review_fault", "shared-quote", ("--fail", "remote"), 48,
               dict(units=4, remote=None, review=1), {"total": 48})

    # Two consumers of remote. Taking the fast branch only releases one of them.
    yield Case(5, "shared_demand", "shared", (), 12, dict(number=4, remote=8), {"total": 12})
    yield Case(5, "ordinary_read", "ordinary", (), 4, dict(number=4, remote=8), {"total": 4})

    for serial in (False, True):
        app = "dashboard-serial" if serial else "dashboard"
        rule = 7 if serial else 6
        yield Case(rule, "success", app, (), 84, dict(standard=12, express=3),
                   dict(standardamount=60, expressamount=24, total=84))
        yield Case(rule, "standard_fault", app, ("--fail", "standard"), None,
                   {"standard": None} if serial else dict(standard=None, express=3),
                   {} if serial else {"expressamount": 24})


def demand_program(shared):
    """Only the host opt-in and final demand differ between the two controls."""
    result = "var combined = early + remote; var save = write(total, combined);" if shared else "var save = write(total, early);"
    source = """
int main() {
    var number = read(number);
    var remote = read(remote);
    var early = decide(number, remote);
    %s
    return save;
}
int decide(int n, int other) {
    if (n < 10) { return n; } else { return other; }
}
""" % result
    manifest = {
        "title": "Demand", "description": "Verify the lifetime of a delayed input.",
        "inputs": [
            {"name": "number", "label": "Number", "value": 4},
            {"name": "remote", "label": "Remote", "value": 8, "delayMs": 350, "cancelable": shared},
        ],
        "outputs": {"total": "Total"},
    }
    return source, manifest
