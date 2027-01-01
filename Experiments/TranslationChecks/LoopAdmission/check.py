# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Independent finite oracle for the warehouse caller in the scalar loop experiment."""
import argparse
from copy import deepcopy
import itertools
import json
import subprocess
from dataclasses import asdict, dataclass, replace
from pathlib import Path
from random import Random

ROOT = Path(__file__).resolve().parents[3]
DLL = ROOT / "Experiments/ScalarActivationChecks/bin/Release/net10.0/ScalarActivationChecks.dll"
LOW, HIGH = -(2**31), 2**31 - 1


def check(ok, *details):
    if not ok:
        raise AssertionError(details)


@dataclass(frozen=True)
class Job:
    local: tuple = (4, 5, 5, 4) * 8
    maxLocal: int = 5
    safety: int = 4
    minutes: int = 600
    setup: int = 1
    remote: tuple = (3,) * 24
    maxRemote: int = 5
    perUnit: int = 2
    delays: tuple = (1, 0, 1)
    repairs: tuple = (2, 0, 4)
    baseMinutes: int = 80
    crewAllowance: int = 16
    toolAllowance: int = 8


def checked(n):
    # Python computes the mathematical integer first. Every source operation
    # has its own boundary, even if a subsequent operation would cancel it.
    if not LOW <= n <= HIGH:
        raise OverflowError
    return n


def execute(j, variant="ordinary"):
    visits = dict.fromkeys(("local", "delays", "remote", "repairs"), -1)
    prices = dict.fromkeys(("local", "remote", "repairs"), 0)
    sums = 0

    def price(which, count):
        prices[which] += 1
        if which == "repairs" and variant == "trap":
            # 1 / (count - 2), with integer division toward zero.
            divisor = count - 2
            return -1 if divisor == -1 else 1 // divisor
        return checked(j.setup + checked(j.perUnit * count))

    def process():
        nonlocal sums
        spent = 0
        for role, queue in (("local", j.local), ("remote", j.remote)):
            if role == "remote" and spent >= j.minutes:
                return spent
            cap = j.maxLocal
            visits[role] = 0
            for count in queue:
                visits[role] += 1
                if spent >= j.minutes:
                    break
                # An empty remote queue leaves the cutoff undemanded. A
                # zero first item still tests the cutoff before skipping.
                if role == "remote" and visits[role] == 1:
                    visits["delays"] = len(j.delays)
                    cap = checked(j.maxRemote - checked(sum(j.delays)))
                if not 0 < count <= min(cap, j.safety):
                    continue
                charge = price(role, count)
                if charge > checked(j.minutes - spent):
                    break
                spent = checked(spent + charge)
        remaining = checked(j.minutes - spent)
        choose = min if variant == "smaller" else max
        selected = choose(j.crewAllowance, j.toolAllowance)
        if variant == "scaled":
            selected = checked(2 * selected)
        sums += 1
        if remaining < checked(j.baseMinutes + selected):
            return spent
        repairs = 0
        visits["repairs"] = 0
        for count in j.repairs:
            visits["repairs"] += 1
            if count:
                repairs = checked(repairs + price("repairs", count))
        return checked(spent + repairs)

    try:
        result = process()
    except OverflowError:
        result = "Overflow"
    except ZeroDivisionError:
        result = "DivisionByZero"
    return dict(result=result, visits=visits, prices=prices, sums=sums)


@dataclass(frozen=True)
class Obligations:
    fork: bool
    early: bool
    handoff: bool


def hidden_sequences(j):
    """All unseen queue contents by behavior for two picks and a one-byte delay.

    Both caps include safety=3. At any live visit counts 4..255 skip, just
    like 0, after the remote cutoff is demanded. A delay can cause a checked
    fault or admit quantities 1 through k, k in 0..3. Vary each input
    independently. No magnitude or prefix formula from the scheduler is used.
    """
    check(j.safety == 3 and len(j.local) == len(j.remote) == 2 and len(j.delays) == 1, j)
    queues = list(itertools.product(range(4), repeat=2))
    classes = {}
    for delay in range(256):
        cap = j.maxRemote - delay
        kind = "fault" if cap < LOW else min(3, max(0, cap))
        classes.setdefault(kind, delay)
    tally_required = repairs_required = True
    handoff = {}
    for left, delay in itertools.product(queues, classes.values()):
        before = replace(j, local=left, delays=(delay,))
        next_required = True
        for right in queues:
            v = execute(replace(before, remote=right))["visits"]
            tally_required &= v["delays"] >= 0
            next_required &= v["repairs"] >= 0
        repairs_required &= next_required
        handoff[left, delay] = next_required
    # Sample actual inputs in each delay class with opposite item contents.
    for delay, left, right in itertools.product(classes.values(), [(0, 0), (3, 3)], [(0, 0), (3, 3)]):
        current = replace(j, local=left, delays=(delay,), remote=right)
        yield current, Obligations(tally_required, repairs_required, handoff[left, delay])


def small_families():
    seed = Job(safety=3, minutes=38, maxRemote=4, baseMinutes=0, toolAllowance=0,
               local=(0, 0), remote=(0, 0), delays=(0,))
    for minimum in (10, 11, 24, 25, 38, 39):
        yield replace(seed, crewAllowance=minimum)
    yield replace(seed, minutes=14, crewAllowance=0)
    yield replace(seed, maxRemote=LOW + 254, crewAllowance=0)
    yield replace(seed, minutes=HIGH - 6, perUnit=-1, setup=0, crewAllowance=0)
    yield replace(seed, baseMinutes=HIGH, crewAllowance=1)


def fixed_cases():
    # These are measured eligibility floors on the published walkthrough,
    # separate from the universal implications checked for the short queues.
    for basis, crew, tools, total, threshold in (
        (80, 16, 8, 326, "entry"), (80, 16, 17, 326, "handoff"),
        (200, 40, 40, 326, "handoff"), (200, 41, 40, 326, "wait"),
        (200, 41, 88, 326, "wait"), (201, 41, 88, 312, "wait")
    ):
        day = Job(baseMinutes=basis, crewAllowance=crew, toolAllowance=tools)
        check(execute(day)["result"] == total, day)
        yield day, "ordinary", threshold
    # The same API with a different library or a changed repair expression.
    for case, variant, expected in (
        (Job(toolAllowance=209), "smaller", 326),
        (Job(toolAllowance=209), "ordinary", 312),
        (Job(baseMinutes=-1, crewAllowance=2**30), "scaled", "Overflow"),
        (Job(baseMinutes=-1, crewAllowance=2**30), "ordinary", 312),
        (Job(), "trap", "DivisionByZero"),
        (Job(toolAllowance=209), "trap", 312),
        (Job(baseMinutes=HIGH), "trap", "Overflow"),
        (Job(baseMinutes=HIGH, minutes=144), "trap", 144),
        (Job(local=(), remote=(), maxRemote=LOW), "ordinary", 14),
        (Job(local=(), remote=(0,), maxRemote=LOW), "ordinary", "Overflow"),
        (Job(repairs=(), delays=()), "ordinary", 312),
        (Job(setup=HIGH, perUnit=2, local=(0,), remote=(0,)), "ordinary", "Overflow"),
        (Job(setup=HIGH, perUnit=2, local=(0,), remote=(0,), baseMinutes=600), "ordinary", 0),
        (Job(setup=0, perUnit=-1, local=(1,), remote=(1,), minutes=HIGH - 1), "trap", "Overflow"),
        (Job(setup=0, perUnit=-1, local=(1,), remote=(1,), minutes=HIGH - 2), "trap", "DivisionByZero")
    ):
        check(execute(case, variant)["result"] == expected, case, variant)
        yield case, variant, None


def extra_cases():
    stream = Random(0xF40)
    variants = ("ordinary", "smaller", "scaled", "trap")
    numbers = (LOW, LOW + 1, -255, -1, 0, 1, 2, 3, 4, 254, 255, 256, HIGH - 1, HIGH)

    def queue():
        return tuple(stream.choice((0, 1, 2, 3, 4, 7, 128, 254, 255)) for _ in range(stream.randrange(7)))

    for i in range(512):
        j = Job(local=queue(), remote=queue(), delays=queue(), repairs=queue(),
                maxLocal=stream.choice(numbers), maxRemote=stream.choice(numbers),
                safety=stream.choice(numbers), minutes=stream.choice(numbers),
                perUnit=stream.choice(numbers), setup=stream.choice(numbers),
                baseMinutes=stream.choice(numbers), crewAllowance=stream.choice(numbers),
                toolAllowance=stream.choice(numbers))
        yield j, variants[i % len(variants)], None


def validate(rows, reports):
    check(len(rows) == len(reports), "Expected one response per job", len(rows), len(reports))
    entry, settled = {}, {}
    for (j, variant, rule), orders in zip(rows, reports):
        expected = execute(j, variant)
        check(len(orders) == 2, "Expected both declaration orders")
        for order, response in enumerate(orders):
            context = (j, variant, order)
            check(response["baseline"] == expected, "checked", context, expected, response)
            check(len(response["worker"]) == 3, "Expected widths 1, 2 and 3")
            for width, attempt in enumerate(response["worker"], start=1):
                where = (context, width)
                check(attempt["observed"] == expected, "scheduled", where, expected, attempt)
                fork, early, eligible = (attempt[k] for k in ("fork", "early", "eligible"))
                check(not fork or width >= 2 and expected["visits"]["delays"] >= 0, "extra tally", where)
                check(not early or width == 3 and eligible, "early without eligibility", where)
                check(not eligible or fork and expected["visits"]["repairs"] >= 0, "extra repairs", where)
                if isinstance(rule, str):
                    want = (width >= 2, width == 3 and rule == "entry", width >= 2 and rule != "wait")
                    check((fork, early, eligible) == want, "eligibility regression", where, want, attempt)
                elif rule:
                    check(not fork or rule.fork, "local could return early", where)
                    check(not early or rule.early, "unseen picks could suppress repairs", where)
                    check(not eligible or rule.handoff, "unseen remote picks could suppress repairs", where)
                    # An eligibility decision cannot depend on hidden byte values.
                    shape = replace(j, local=(), remote=(), delays=())
                    check(entry.setdefault((shape, width), (fork, early)) == (fork, early),
                          "entry read hidden items", where)
                    check(settled.setdefault((replace(j, remote=()), width), eligible) == eligible,
                          "handoff read hidden items", where)


def reject_mutants(rows, reports, witnesses):
    # Keep the observed values and all execution counts. Change only a claim
    # about when a successfully executed operation could have started.
    edits = {
        "fork": (dict(fork=True), "local could return early"),
        "early": (dict(fork=True, early=True, eligible=True), "unseen picks could suppress repairs"),
        "handoff": (dict(fork=True, eligible=True), "unseen remote picks could suppress repairs"),
    }
    for key, (change, reason) in edits.items():
        i = witnesses[key]
        bad = deepcopy(reports[i])
        bad[0]["worker"][2].update(change)
        try:
            validate([rows[i]], [bad])
        except AssertionError as error:
            check(error.args[0][0] == reason, "Unexpected rejection", error)
        else:
            raise AssertionError(("Accepted unsafe schedule", key, rows[i]))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--quick", action="store_true", help="omit seeded stress cases")
    parser.add_argument("--reference-only", action="store_true", help="exercise Python without running Give")
    args = parser.parse_args()
    rows = list(fixed_cases())
    witnesses = {}
    for seed in small_families():
        for j, proof in hidden_sequences(seed):
            v = execute(j)["visits"]
            if v["delays"] >= 0 and not proof.fork:
                witnesses.setdefault("fork", len(rows))
            if v["repairs"] >= 0 and proof.fork and not proof.early and proof.handoff:
                witnesses.setdefault("early", len(rows))
            if v["repairs"] >= 0 and proof.fork and not proof.handoff:
                witnesses.setdefault("handoff", len(rows))
            rows.append((j, "ordinary", proof))
    check(witnesses.keys() == {"fork", "early", "handoff"}, "Missing unsafe counterfactuals", witnesses)
    if not args.quick:
        rows.extend(extra_cases())
    if args.reference_only:
        for j, variant, _ in rows:
            execute(j, variant)
        print(f"PASS Python reference only, {len(rows)} requests, three unsafe admission witnesses")
        return
    data = "".join(json.dumps(dict(job=asdict(j), variant=v)) + "\n" for j, v, _ in rows)
    run = subprocess.run(["dotnet", DLL, "--policy-oracle"], input=data, cwd=ROOT,
                         text=True, stdout=subprocess.PIPE, timeout=180, check=True)
    reports = [json.loads(line) for line in run.stdout.splitlines()]
    validate(rows, reports)
    reject_mutants(rows, reports, witnesses)
    print(f"PASS {len(rows)} jobs, {len(rows) * 6} scheduled comparisons in both declaration orders, "
          "three unsafe admissions rejected")


if __name__ == "__main__":
    main()
