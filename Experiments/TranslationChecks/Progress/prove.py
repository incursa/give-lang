# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Prove the signed cursor bound used by Give loops and direct tail calls."""
import argparse

import z3 as z

LOW, HIGH = -(1 << 31), (1 << 31) - 1
DISTANCE = HIGH - LOW


def verify(verbose=False):
    proven = rejected = 0

    def claim(label, assuming, statement, *, mutation=False):
        nonlocal proven, rejected
        solver = z.Solver()
        solver.set(timeout=5000)
        solver.add(*assuming)
        # An unreachable hypothesis is a mistake in this checker.
        if solver.check() != z.sat:
            raise AssertionError(f"Empty or undecided premise for {label}")
        solver.add(z.Not(statement))
        verdict = solver.check()
        if verdict == z.unknown:
            raise AssertionError(f"{label}: {solver.reason_unknown()}")
        if mutation:
            if verdict != z.sat:
                raise AssertionError(f"Did not detect {label}")
            rejected += 1
            if verbose:
                print(f"Counterexample to {label}: {solver.model()}")
        else:
            if verdict != z.unsat:
                raise AssertionError(f"{label}: {solver.model()}")
            proven += 1
            if verbose:
                print("Proved", label)

    # cursor and end are signed int values. A driver visit and its
    # allowance are signed long values. Relate the widened difference
    # to subtraction in the original word for a nonempty range.
    first, last = z.BitVecs("first last", 32)
    wide = z.SignExt(32, last) - z.SignExt(32, first)
    claim("widen endpoints before subtracting", [first < last],
          z.And(wide > 0, wide <= DISTANCE, wide == z.ZeroExt(32, last - first)))
    claim("empty range", [first >= last], wide <= 0)
    claim("signed subtraction before widening", [first < last],
          wide == z.SignExt(32, last - first), mutation=True)

    def valid(i):
        return z.And(LOW <= i, i <= HIGH)

    def distance(i, bound, direction):
        gap = direction * (bound - i)
        return z.If(gap > 0, gap, 0)

    start, cursor, end, step, visits = z.Ints("start cursor end step visits")
    extra, failed = z.Bools("extra failed")
    for sign, label in [(1, "ascending"), (-1, "descending")]:
        # No property of the previous steps is needed besides the
        # invariant. In particular a cursor loop can vary its stride.
        origin = [valid(start), valid(end)]
        count = distance(start, end, sign)
        before = distance(cursor, end, sign)
        inside = cursor < end if sign == 1 else cursor > end
        advanced = cursor + sign * step
        after = distance(advanced, end, sign)
        invariant = origin + [valid(cursor), visits >= 0, visits + before <= count]
        active = invariant + [inside]
        walking = active + [step > 0, valid(step)]
        success = walking + [valid(advanced)]
        prefix = label + " "
        claim(prefix + "initial bound", origin,
              z.And(count >= 0, count <= DISTANCE, distance(start, end, sign) <= count))
        claim(prefix + "driver has a visit for the next test", active, visits + 1 <= count)
        claim(prefix + "driver index always fits", active,
              valid((start if sign == 1 else end) + visits))
        claim(prefix + "unit progress cannot overflow", walking + [step == 1],
              z.And(valid(advanced), after == before - 1))
        claim(prefix + "strict progress", success, after < before)
        claim(prefix + "invariant survives a transfer", success, visits + 1 + after <= count)
        claim(prefix + "exhaustion implies base case", invariant + [visits == count], z.Not(inside))
        claim(prefix + "jump across the bound", success + [sign * (advanced - end) >= 0],
              z.And(after == 0, visits + 1 <= count))
        claim(prefix + "failed addition does not need another visit",
              walking + [z.Not(valid(advanced))], z.And(after == 0, visits + 1 <= count))

        # A pure residual condition may fail. A logical short circuit
        # prevents us even asking about its value on an empty interval.
        for recursive_on_true in (False, True):
            left = inside if recursive_on_true else z.Not(inside)
            source = z.And(left, extra) if recursive_on_true else z.Or(left, extra)
            source_next = source if recursive_on_true else z.Not(source)
            needs_test = left if recursive_on_true else z.Not(left)
            driver = before > 0
            branch = extra if recursive_on_true else z.Not(extra)
            claim(prefix + ("continue on true" if recursive_on_true else "early return"),
                  invariant,
                  z.And(needs_test == driver,
                        z.And(needs_test, failed) == z.And(driver, failed),
                        z.And(source_next, z.Not(failed)) == z.And(driver, z.Not(failed), branch)))

        claim(prefix + "zero step", active + [step == 0], after < before, mutation=True)
        claim(prefix + "moving limit", success + [valid(end + sign * step)],
              distance(advanced, end + sign * step, sign) < before, mutation=True)
        claim(prefix + "continue on OR", invariant,
              z.Implies(z.Or(inside, extra), before > 0), mutation=True)
        claim(prefix + "late test after leaving range", invariant,
              z.And(inside, failed) == failed, mutation=True)
    print(f"PASS {proven} cursor arithmetic and guard obligations, {rejected} rejected mutations, Z3 {z.get_version_string()}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--verbose", action="store_true")
    verify(parser.parse_args().verbose)
