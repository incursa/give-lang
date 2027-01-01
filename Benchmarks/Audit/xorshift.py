"""Correctness oracle for the generated two-seed uint32 task. Never used as timing data."""

from functools import lru_cache

SEEDS = (123456789, 987654321)
MASK = (1 << 32) - 1


def step(x):
    x ^= (x << 13) & MASK
    x ^= x >> 17
    return x ^ ((x << 5) & MASK)


def apply(columns, x):
    """Linear map over GF(2), independent of any benchmark implementation."""
    result = 0
    while x:
        bit = x & -x
        result ^= columns[bit.bit_length() - 1]
        x ^= bit
    return result


@lru_cache(maxsize=128)
def pair(rounds):
    if type(rounds) is not int or not 0 <= rounds <= MASK:
        raise ValueError("rounds must be a uint32")
    a, b = SEEDS
    power = [step(1 << bit) for bit in range(32)]
    while rounds:
        if rounds & 1:
            a, b = apply(power, a), apply(power, b)
        rounds >>= 1
        power = [apply(power, x) for x in power]
    return a, b, (a + b) & MASK


def replay():
    """Actually execute both loops once through 8M rounds, checking intermediate states."""
    a, b = SEEDS
    previous = 0
    for rounds in (0, 1, 2, 8, 10, 16, 32, 100, 256, 1024, 4096, 10000, 100000, 1000000, 8000000):
        for _ in range(previous, rounds):
            a = step(a)
            b = step(b)
        expected = pair(rounds)
        if (a, b, (a + b) & MASK) != expected:
            raise ValueError(f"oracle disagrees with iterative replay at {rounds}")
        yield dict(rounds=rounds, left=a, right=b, total=expected[2])
        previous = rounds
