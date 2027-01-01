# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check the arithmetic lemmas used by GroupedRows.Bounds, independently of Give."""
import argparse
import json
from pathlib import Path
import subprocess

import z3 as smt

MIN, MAX = -(1 << 31), (1 << 31) - 1
proofs = mutations = 0


def check(name, premises, conclusion, *, reject=False):
    global proofs, mutations
    solver = smt.Solver()
    solver.set(timeout=5000)
    solver.add(*premises)
    if solver.check() != smt.sat:
        raise AssertionError(f"{name} has no confirmed example")
    solver.add(smt.Not(conclusion))
    status = solver.check()
    if status == smt.unknown:
        raise AssertionError(f"{name} undecided: {solver.reason_unknown()}")
    if reject:
        if status != smt.sat:
            raise AssertionError(f"Missed mutation: {name}")
        mutations += 1
        if verbose:
            print(f"counterexample to {name}: {solver.model()}")
    else:
        if status != smt.unsat:
            raise AssertionError(f"{name}: {solver.model()}")
        proofs += 1
        if verbose:
            print("proved", name)


def lower(a, b):
    return smt.If(a < b, a, b)


def upper(a, b):
    return smt.If(a > b, a, b)


def inside(value, low=MIN, high=MAX):
    return smt.And(low <= value, value <= high)


def endpoints():
    a, x, b, c, y, d = smt.Ints("a x b c y d")
    box = [inside(x, a, b), inside(y, c, d)]
    check("add", box, inside(x + y, a + c, b + d))
    corners = (a*c, a*d, b*c, b*d)
    # Some corner attains at least the given product and some corner
    # attains at most it. No division, rounding or endpoint order assumption.
    check("multiply", box, smt.And(smt.Or(*(p <= x*y for p in corners)),
                                   smt.Or(*(p >= x*y for p in corners))))
    check("only two corners", box, inside(x*y, lower(a*c, b*d), upper(a*c, b*d)), reject=True)
    check("signed endpoint arithmetic in long", [inside(x), inside(y)],
          smt.And(inside(x*y, -(1 << 63), (1 << 63) - 1),
                  inside(x+y, -(1 << 63), (1 << 63) - 1)))


def quotient():
    x, y, d, q, v, r, s = smt.Ints("x y d q v r s")

    def trunc(t, div, rem):
        # d is positive. Division of a negative dividend truncates toward zero.
        return smt.And(t == d*div + rem, rem > -d, rem < d,
                       smt.If(t >= 0, smt.And(div >= 0, rem >= 0),
                              smt.And(div <= 0, rem <= 0)))

    defined = [d > 0, trunc(x, q, r)]
    check("division by a fixed positive denominator is monotone",
          [*defined, x <= y, trunc(y, v, s)], q <= v)
    check("signed division cannot overflow", [*defined, inside(x)], inside(q))
    a, b = smt.Ints("a b")
    check("signed remainder", [*defined, inside(x, a, b)],
          inside(r, upper(lower(0, a), 1-d), lower(upper(0, b), d-1)))
    check("nonnegative remainder", defined, r >= 0, reject=True)


def masks():
    x, y = smt.BitVecs("x y", 32)
    check("and with signed argument", [x >= 0], inside(x & y, 0, x))
    check("and with signed mask", [y >= 0], inside(x & y, 0, y))
    check("unrestricted and is nonnegative", [], (x & y) >= 0, reject=True)
    for bits in range(32):
        ceiling = (1 << bits) - 1
        check(f"or and xor upper bound for {bits} live bits",
              [inside(x, 0, ceiling), inside(y, 0, ceiling)],
              smt.And(inside(x | y, 0, ceiling), inside(x ^ y, 0, ceiling)))
    check("or is bounded by maximum operand", [x >= 0, y >= 0],
          (x | y) <= upper(x, y), reject=True)


def sum_limit():
    # Compute how many contributions of a given sign the checked
    # accumulator can take. int.MinValue is widened before division.
    magnitude, divisor, q, n = smt.Ints("magnitude divisor q n")
    valid = [smt.Or(magnitude == MAX, magnitude == -MIN), divisor > 0,
             divisor <= magnitude, q >= 0, magnitude == q*divisor + (magnitude % divisor),
             n >= 0, n <= q]
    check("quotient caps the count", valid, n*divisor <= magnitude)
    check("allowing one more", [*valid, n == q], (n+1)*divisor <= magnitude, reject=True)

    a, b, count, u, v, x, y = smt.Ints("a b count u v x y")
    low, high = lower(a, 0), upper(b, 0)
    proved = [a <= b, count >= 0, low*count >= MIN, high*count <= MAX]

    def partial(size, value):
        return inside(value, low*size, high*size)

    check("empty partial", proved, partial(0, 0))
    check("singleton", [*proved, inside(x, a, b)], partial(1, x))
    combine = [*proved, u >= 0, v >= 0, u+v <= count, partial(u, x), partial(v, y)]
    check("merge disjoint partials", combine, partial(u+v, x+y))
    check("any admissible partial fits output field",
          [*proved, n >= 0, n <= count, partial(n, x)],
          smt.And(inside(x, low*count, high*count), inside(x)))
    check("ignoring the number of rows for this key",
          [*proved, count == 1, partial(1, x), partial(1, y)], inside(x+y), reject=True)
    z = smt.Int("z")
    check("only the final sum matters",
          [inside(x), inside(y), inside(z), inside(x+y), inside(x+y+z)], inside(x+z), reject=True)


def monoids():
    x, y, z = smt.Ints("x y z")
    for name, op in [("sum", lambda a, b: a+b), ("min", lower), ("max", upper)]:
        check(f"{name} associativity", [], op(x, op(y, z)) == op(op(x, y), z))
        check(f"{name} commutativity", [], op(x, y) == op(y, x))
        # The source seeds each group with zero. For min and max that
        # seed is part of the reduction, not an identity on arbitrary rows.
        check(f"{name} extra zero in a private table", [],
              op(op(0, x), op(0, y)) == op(0, op(x, y)))
    check("discard min seed", [x > 0], lower(0, x) == x, reject=True)
    check("discard max seed", [x < 0], upper(0, x) == x, reject=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--verbose", action="store_true")
    parser.add_argument("--assembly", type=Path, help="Also check evidence from the ArrayChecks test assembly")
    args = parser.parse_args()
    verbose = args.verbose
    endpoints()
    quotient()
    masks()
    sum_limit()
    monoids()
    if args.assembly:
        import runpy
        witness = runpy.run_path(str(Path(__file__).with_name("witness.py")))
        rows = subprocess.check_output(["dotnet", args.assembly, "--grouped-bounds"], text=True)
        witness["run"]([json.loads(line) for line in rows.splitlines()])
    print(f"PASS {proofs} arithmetic obligations, {mutations} rejected mutations, Z3 {smt.get_version_string()}")
