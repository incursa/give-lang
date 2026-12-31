"""Independent output and task accounting for the untimed BOTS diagnostics."""
import functools
import subprocess


@functools.cache
def queens(n):
    """Count valid boards at each depth by propagating occupied bit masks."""
    counts = [0] * (n + 1)

    def place(depth, cols, left, right):
        counts[depth] += 1
        free = ((1 << n) - 1) & ~(cols | left | right)
        while free:
            bit = free & -free
            free ^= bit
            place(depth + 1, cols | bit, (left | bit) << 1, (right | bit) >> 1)

    place(0, 0, 0, 0)
    return counts


def sort_splits(size, cutoff):
    if size < cutoff:
        return 0
    q = size // 4
    return 1 + 3 * sort_splits(q, cutoff) + sort_splits(size - 3 * q, cutoff)


def inspect(case, output):
    actual, team, created, completed, waits, workers = map(int, output.split())
    if team != (case.threads or 1) or created != completed:
        raise ValueError(f"Team or completion mismatch for {case}: {output}")
    if not (int(completed > 0) <= workers <= min(completed, team)):
        raise ValueError(f"Invalid worker participation for {case}: {output}")
    stats = dict(actual=actual, team=team, completing_threads=workers, explicit_created=created,
                 explicit_completed=completed, taskwait_begins=waits)
    n = case.size
    if case.kernel == "sort":
        expected = n
        # Every sort split adds 6 tasks and 2 waits. Each recursive merge
        # split adds 2 tasks and 1 wait. A single task starts the entire sort.
        splits = sort_splits(n, case.cutoff)
        merges = waits - 2 * splits if case.threads else 0
        if merges < 0 or (case.threads and n > 2 * case.cutoff + 1 and not merges):
            raise ValueError(f"Inconsistent merge splits for {case}: {output}")
        stats.update(sort_splits=splits, inferred_parallel_merge_splits=merges)
        tasks = 1 + 6 * splits + 2 * merges if case.threads else 0
        expected_waits = 2 * splits + merges if case.threads else 0
    else:
        counts = queens(n)
        expected = counts[-1]
        depth = min(case.cutoff, n)
        tasks = n * sum(counts[:depth])
        # Nonterminal calls still wait once at the cutoff before returning.
        expected_waits = sum(counts[:min(depth + 1, n)]) if case.threads else 0
        stats.update(valid_prefixes=counts, candidate_tests=n * sum(counts[:-1]),
                     rejected_in_explicit_tasks=tasks - sum(counts[1:depth + 1]),
                     prefix_bytes_copied=n * sum(i * counts[i] for i in range(depth)))
    if (actual, created, waits) != (expected, tasks, expected_waits):
        raise ValueError(f"{case} got {output}, expected {(expected, tasks, expected_waits)}")
    return stats


def verify(entries, out, environment):
    for case, entry in entries.items():
        cmd = entry["command"]
        output = subprocess.check_output([out / cmd[0], *cmd[1:]], text=True,
                                         env=environment(case, True), timeout=60)
        entry["observed"] = inspect(case, output)
        print(case, entry["observed"])

    # The upstream process returns 0 even on unsuccessful verification.
    # Exercise the actual parser independently of the diagnostic executable.
    case = next(iter(entries))
    row = f"Sort;N={case.size}:Q=2048:I=20:M=2048;Serial;none;1;successful;0.123456;n/a;n/a;0.00;0.00;"
    if case.parse(row) != 123456:
        raise ValueError("Incorrect timer conversion")
    rejected = []
    for field, bad in [("successful", "UNSUCCESSFUL"), ("successful", "n/a"),
                       ("Q=2048", "Q=1024"), ("Serial", "OpenMP (using tasks)"),
                       (";1;", ";2;"), ("0.123456", "nan"), ("0.123456", "0.000000")]:
        try:
            case.parse(row.replace(field, bad))
        except ValueError:
            rejected.append(bad)
        else:
            raise ValueError(f"Accepted malformed control {bad}")
    return rejected
