"""Pure, deterministic trace oracle. No wall clock or service invocations."""
from heapq import heappop, heappush
from itertools import permutations, product
from random import Random
from statistics import median

N, BURST, LIMIT, BLOCKS = 16384, 16, 8, 12
ARMS = ("direct", "matched", "give")
CELLS = tuple(product(("completed", "held"), ("jit", "aot")))


def require(test, message):
    if not test:
        raise ValueError(message)


def schedule():
    rng = Random(3124)
    orders = list(permutations(ARMS))
    for i, order in enumerate(orders):
        group = [(m, rt, a) for m, rt in rng.sample(CELLS, len(CELLS)) for a in order]
        for j, sequence in enumerate((group, group[::-1])):
            for key in sequence:
                yield (2*i + j + 1, *key)


def fails(i):
    return i % 128 == (17 * (i // 128) + 13) % 128


def quantiles(values):
    ordered = sorted(values)
    return {f"p{p}": ordered[(p * len(values) + 99) // 100 - 1] for p in (50, 95, 99, 100)}


def inspect(output, mode, rt, arm):
    lines = output.splitlines()
    require(len(lines) == N + 2 and (mode, rt) in CELLS and arm in ARMS, "incomplete or unknown case")
    require(lines[0] == f"10.0.16|{rt == 'jit'}|1|{mode}|{arm}", "deployment")
    frequency, user, kernel, allocated = map(int, lines[1].split("|"))
    require(frequency >= 1_000_000 and min(user, kernel, allocated) >= 0 and user+kernel > 0, "clocks")
    return _events(lines[2:], mode, frequency, user, kernel, allocated)


def verify_simulation(output, mode, rt, arm):
    lines = output.splitlines()
    require(len(lines) == N+1 and (mode, rt) in CELLS and arm in ARMS, "simulation length")
    require(lines[0] == f"virtual|10.0.16|{rt == 'jit'}|1|{mode}|{arm}", "simulation identity")
    evidence = _events(lines[1:], mode, 1_000_000, None, None, None)
    require(evidence["peak"] == (8 if mode == "held" else 1) and evidence["queued"] == 48
            and evidence["admission_late"] >= 32, "synthetic stall or overlap")
    return evidence


def _events(records, mode, frequency, user, kernel, allocated):
    window = 1024 * frequency // 1000
    all_times, queue, service, release, good, bad = [], [], [], [], [], []
    pending = []
    peak = backlog = end = last_start = missed = 0
    for i, line in enumerate(records):
        index, account, start, issue, second, returned, freed, done, calls, result = map(int, line.split("|"))
        due = i // BURST * frequency // 1000
        require(index == i and account == i % 2048 + 1 and calls == 12, "input or provider order")
        require(max(due, last_start) <= start <= issue <= second <= returned <= done, "chronology")
        last_start = start
        while pending and pending[0] <= start:
            heappop(pending)
        heappush(pending, done)
        peak = max(peak, len(pending))
        require(len(pending) <= LIMIT, "over-admitted")
        # Count all arrivals through this tick, including equal-time peers and the next admission.
        arrived = min(N, BURST * (((start + 1) * 1000 - 1) // frequency + 1))
        backlog = max(backlog, arrived - i)
        if mode == "held":
            earliest = issue + (frequency + 4999) // 5000
            require(max(earliest, returned) <= freed <= done, "early or missing release")
            release.append(freed - earliest)
        else:
            require(freed == -1, "unexpected release")
        require(result == (-1 if fails(i) else 4 * account + 28), "reply or fault")
        duration = done - due
        all_times.append(duration)
        (bad if fails(i) else good).append(duration)
        queue.append(start - due)
        service.append(done - start)
        missed += done > window
        end = max(end, done)
    require(len(bad) == 128 and (peak > 1 if mode == "held" else peak == 1), "fault mix or overlap")
    def us(ticks):
        return ticks * 1e6 / frequency
    def describe(data):
        return {k: us(x) for k, x in quantiles(data).items()}
    if user is None:
        return dict(virtual=True, requests=N, errors=len(bad), peak=peak, queued=backlog,
                    admission_late=sum(x * 1000 >= frequency for x in queue),
                    releases=len(release), asset=N, offset=N)
    return dict(n=N, errors=len(bad), asset=N, offset=N, peak=peak, queued=backlog,
                arrival_us=describe(all_times), service_us=describe(service), queue_us=describe(queue),
                success_us=describe(good), failure_us=describe(bad),
                release_late_us=describe(release) if release else None,
                window_misses=missed, drain_us=us(max(0, end - window)),
                admission_late=sum(x * 1000 >= frequency for x in queue),
                release_late=sum(x * 1000 >= frequency for x in release),
                offered=N * frequency / window, window_rate=(N - missed) * frequency / window,
                achieved=N * frequency / max(end, window), success_rate=len(good) * frequency / max(end, window),
                user_us=user/N, kernel_us=kernel/N, cpu_us=(user+kernel)/N, allocated=allocated/N)


def paired(data):
    order = tuple(schedule())
    require(set(data) == set(order), "missing arm or block")
    rank = {key: pos for pos, key in enumerate(order)}
    for m, rt in CELLS:
        for reference in ("matched", "direct"):
            def pairs():
                for i in range(1, BLOCKS + 1):
                    a, b = (i, m, rt, "give"), (i, m, rt, reference)
                    yield data[a], data[b], rank[a] < rank[b]
            samples = list(pairs())
            estimates = {}
            for name in ("arrival_us.p95", "arrival_us.p99", "service_us.p95", "queue_us.p95",
                         "cpu_us", "allocated", "achieved", "success_rate"):
                def value(row):
                    outer, _, inner = name.partition(".")
                    return row[outer][inner] if inner else row[outer]
                if any(value(b) == 0 for _, b, _ in samples):
                    estimates[name] = None
                    continue
                ratios = [value(a)/value(b) for a, b, _ in samples]
                bounds = sorted(ratios)
                groups = [median(x for x, (_, _, first) in zip(ratios, samples, strict=True) if first == g)
                          for g in (True, False)]
                estimates[name] = dict(raw=ratios, median=median(ratios), lo=bounds[2], hi=bounds[9],
                                       minimum=bounds[0], maximum=bounds[-1], first=groups[0], last=groups[1],
                                       odd=median(ratios[::2]), even=median(ratios[1::2]))
            primary = estimates["arrival_us.p95"]
            warnings = {}
            for j, arm in enumerate(("give", reference)):
                affected = [i for i, pair in enumerate(samples, 1) if any(
                    pair[j][field] for field in ("window_misses", "admission_late", "release_late"))]
                warnings[arm] = affected
            if reference == "matched" and primary is not None:
                estimates["screen"] = dict(
                    threshold=1.20, at_or_below=primary["median"] <= 1.20,
                    crosses=primary["lo"] <= 1.20 <= primary["hi"],
                    order_split=(primary["first"] <= 1.20) != (primary["last"] <= 1.20))
            estimates["overload_blocks"] = warnings
            yield m, rt, reference, estimates
