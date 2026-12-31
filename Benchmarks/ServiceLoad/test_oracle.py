"""Only synthetic integer traces. No clock calls or service launches."""
from collections import Counter
from itertools import permutations
import unittest

from evidence import observe
from oracle import ARMS, CELLS, N, fails, inspect, paired, quantiles, schedule


def fixture(mode, stalled=False):
    lines = [f"10.0.16|True|1|{mode}|give", "1000000|350|100|1638400"]
    for i in range(N):
        account = i % 2048 + 1
        when = (i // 16) * 1000 + (2500 if stalled else 0)
        fault = ((i - 13 - 17 * (i // 128)) % 128) == 0
        if mode == "held":
            start = when + (i % 16) // 8 * 250 + i % 8
            released, done = start + 201, start + 204
        else:
            start = when + i % 16 * 4
            released, done = -1, start + 3
        lines.append("|".join(map(str, (i, account, start, start+1, start+2, start+3,
                                         released, done, 12, -1 if fault else 4 * account + 28))))
    return lines


class Scheduled(unittest.TestCase):
    def test_order(self):
        order = list(schedule())
        self.assertEqual(len(set(order)), 144)
        for i in range(0, 144, 24):
            self.assertEqual([r[1:] for r in order[i:i+12]], [r[1:] for r in order[i+12:i+24][::-1]])
        for mode, rt in CELLS:
            sequences = [tuple(a for b, m, t, a in order if (b, m, t) == (i, mode, rt)) for i in range(1, 13)]
            self.assertEqual(Counter(sequences), dict.fromkeys(permutations(ARMS), 2))

    def test_expected_faults(self):
        faults = [i for i in range(N) if fails(i)]
        self.assertEqual(faults[:3], [13, 158, 303])
        self.assertEqual(Counter(i % 128 for i in faults), dict.fromkeys(range(128), 1))

    def test_queue_delay_is_included(self):
        held = inspect("\n".join(fixture("held")), "held", "jit", "give")
        self.assertEqual(held["peak"], 8)
        self.assertEqual(held["errors"], 128)
        self.assertEqual(held["offered"], 16000)
        self.assertEqual(held["arrival_us"]["p95"], 461)
        self.assertEqual(held["service_us"]["p95"], 204)
        self.assertEqual(held["release_late_us"]["p99"], 0)
        self.assertEqual(held["allocated"], 100)
        slow = inspect("\n".join(fixture("held", stalled=True)), "held", "jit", "give")
        self.assertEqual(slow["service_us"], held["service_us"])
        self.assertEqual(slow["arrival_us"]["p95"], 2961)
        self.assertEqual(slow["admission_late"], N)
        self.assertEqual(slow["queued"], 48)
        self.assertEqual(slow["window_misses"], 32)
        self.assertLess(slow["achieved"], slow["offered"])

    def test_quantile_and_pairing(self):
        self.assertEqual(quantiles(list(range(1, 101)))["p99"], 99)
        data = inspect("\n".join(fixture("completed")), "completed", "jit", "give")
        self.assertEqual(data["peak"], 1)
        values = {k: data for k in schedule()}
        pairs = list(paired(values))
        self.assertEqual(len(pairs), 8)
        for _, _, _, p in pairs:
            self.assertEqual(p["arrival_us.p95"]["raw"], [1] * 12)
        values.pop(next(iter(values)))
        with self.assertRaises(ValueError):
            list(paired(values))

    def test_record_guards(self):
        key = (1, "completed", "jit", "give")
        row = dict(key=list(key), code=0, stderr="", stdout="\n".join(fixture("completed")),
                   start="2026-01-01T02:00:00+00:00", end="2026-01-01T02:00:02+00:00")
        self.assertEqual(observe(row, key)["window_misses"], 0)
        for edit in (dict(code=2), dict(end="2026-01-01T01:00:00+00:00"),
                     dict(start="2026-01-01T02:00:00"), dict(stderr="error"),
                     dict(key=list(key[:-1])+["matched"]), dict(stdout="virtual|" + row["stdout"])):
            with self.assertRaises(ValueError):
                observe(row | edit, key)

    def test_invalid_traces(self):
        rows = fixture("held")
        for i, field, wrong in ((0, 0, 1), (0, 1, 2), (0, 6, 200), (0, 8, 21), (13, 9, 84),
                                (16, 2, 999), (8, 2, 10), (0, 7, 200)):
            changed = rows.copy()
            parts = changed[i+2].split("|")
            parts[field] = str(wrong)
            changed[i+2] = "|".join(parts)
            with self.assertRaises(ValueError):
                inspect("\n".join(changed), "held", "jit", "give")
        with self.assertRaises(ValueError):
            inspect("\n".join(rows[:-1]), "held", "jit", "give")
        with self.assertRaises(ValueError):
            inspect("\n".join(rows), "held", "aot", "give")


if __name__ == "__main__":
    unittest.main()
