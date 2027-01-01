"""Fixed adversarial rows and independent Python integer oracles."""
from datetime import date
from ipaddress import IPv4Address, IPv4Network
from random import Random

MAX, MIN = 2**63 - 1, -2**63
LO, HI, IP = -(2**31), 2**31-1, 2**32-1
COUNT = 2048
CASES = ("valid", "mixed")
EDGES = {
    "capacity": [(21, 1, 5, 2), (0, 0, 0, MAX), (1, 2, 0, 9), (MAX, 0, 1, 0),
                 (MAX, MAX-1, MAX, MAX-1), (MAX, 0, MAX, 7), (8, 5, 2, 0)],
    "alpha": [(210, 128, 60, 255), (255, 0, 255, 0), (255, 255, 0, 255), (0, 0, 255, 1),
              (1, 30, 0, 34), (0, 30, 1, 34), (255, 1, 255, 255)],
    "route": [(0x0a010203, 0x0a000000, 8, 42), (IP, 0, 0, IP), (0, 1, 32, 0), (IP, IP, 32, IP),
              (2**31, 0, 1, 1), (0, 1, 31, 5), (IP, IP-1, 31, 0)],
    "orient": [(2, 4, 3, 1), (0, 0, 0, 0), (1, 2, 3, 6), (LO, LO, HI, LO),
               (LO, LO, LO, HI), (HI, HI, HI, HI), (LO, 1, 0, HI)],
    "civil": [(2024, 2, 29, 17), (1, 1, 1, 0), (9999, 12, 31, 1439), (2000, 2, 29, 0),
              (1900, 3, 1, 0), (2023, 2, 28, 1439), (2400, 12, 31, 1)],
}
FAULTS = {
    "capacity": [(1, 0, 0, 0), (MAX, 0, 1, 1), (MAX, 1, 2, MAX), (MIN, MAX, 0, 0),
                 (MAX, -1, 0, 1), (0, 0, -1, 1), (1, 0, 0, -1)],
    "alpha": [(MIN, 0, 0, MAX), (0, 256, 0, 1), (255, 255, -1, 255), (0, 1, 1, MAX)],
    "route": [(0, 0, -1, 1), (0, 0, 33, 1), (IP+1, IP, 32, 0), (0, -1, 0, 1),
              (0, 0, 0, -1), (0, 0, MAX, 1), (MIN, 0, 32, 3)],
    "orient": [(HI+1, 1, 0, 0), (0, LO-1, 1, 0), (MAX, MAX, MAX, MAX),
               (1, 2, MIN, MAX), (LO, 1, 0, HI+1)],
    "civil": [(1900, 2, 29, 0), (2100, 2, 29, 0), (2000, 13, 1, 0), (2024, 4, 31, 0),
              (0, 1, 1, 1), (10000, 1, 1, 1), (2024, 1, 1, 1440), (MIN, MAX, 1, -1)],
}
FAMILIES = tuple(EDGES)


def oracle(family, a, b, c, d):
    invalid = 4, 0
    if family == "capacity":
        if min(a, b, c, d) < 0:
            return invalid
        remaining = max(0, a-b)
        if remaining and not c:
            return 2, 0
        total = d + (-(-remaining // c) if remaining else 0)
        return (1, 0) if total > MAX else (0, total)
    if family == "alpha":
        if not all(x in range(256) for x in (a, b, c, d)):
            return invalid
        scale = 255*(b+d) - b*d
        if not scale:
            return 0, 0
        quotient, tail = divmod(a*b*255 + c*d*(255-b), scale)
        return 0, quotient + int(2*tail >= scale)
    if family == "route":
        if not all(0 <= x <= IP for x in (a, b, d)) or not 0 <= c <= 32:
            return invalid
        return 0, d if IPv4Address(a) in IPv4Network((b, c), strict=False) else -1
    if family == "orient":
        if min(a,b,c,d) < LO or max(a,b,c,d) > HI:
            return invalid
        return 0, a*d - b*c
    if family == "civil":
        if not 0 <= d < 1440:
            return invalid
        try:
            return 0, (date(a,b,c).toordinal()-1)*1440 + d
        except (ValueError, OverflowError):
            return invalid
    raise ValueError(family)


def draw(family, rng):
    if family == "capacity":
        return rng.randrange(10**9), rng.randrange(10**9), rng.randrange(1, 65537), rng.randrange(10**7)
    if family == "alpha":
        return tuple(rng.randrange(256) for _ in range(4))
    if family == "route":
        net, width = rng.getrandbits(32), rng.randrange(33)
        address = (net ^ rng.getrandbits(32-width)) if rng.randrange(2) else rng.getrandbits(32)
        return address, net, width, rng.getrandbits(32)
    if family == "orient":
        return tuple(rng.randint(LO, HI) for _ in range(4))
    value = date.fromordinal(rng.randint(1, date.max.toordinal()))
    return value.year, value.month, value.day, rng.randrange(1440)


def labels(family, case):
    if case not in CASES:
        raise ValueError(case)
    rng = Random(481712 + FAMILIES.index(family))
    good, bad = EDGES[family], FAULTS[family]
    rows = []
    for i in range(COUNT):
        data = good[i] if i < len(good) else draw(family, rng)
        fault = case == "mixed" and i % 16 == 15
        if fault:
            data = bad[(i // 16) % len(bad)]
        status, value = oracle(family, *data)
        if bool(status) != fault or not MIN <= value <= MAX or (fault and value != 0):
            raise ValueError((family, case, i, data, status, value))
        rows.append((*data, status, value))
    return rows


def csv(rows):
    return "".join(",".join(map(str, row)) + "\n" for row in rows).encode("ascii")
