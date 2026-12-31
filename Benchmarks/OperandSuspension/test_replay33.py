"""Recalculate paired results from the original counters, without running the drivers."""
from contextlib import redirect_stdout
from copy import deepcopy
import gzip
from io import StringIO
import json
from statistics import median
import unittest

import report33 as r
import stage33


COLD = r.HERE / "cold33.json.gz"


def launch(row):
    lines = row["output"].splitlines()
    wall, user, system, allocated = zip(*(map(int, x.split("|")) for x in lines[3:19]))
    return {
        "ns": median(wall) / 8192,
        "cpu_ns": (sum(user) + sum(system)) * 1000 / 131072,
        "managed_bytes": sum(allocated) / 131072,
        "throughput": 131072 * 10**9 / sum(wall),
    }


def raw(data, i=0):
    return data["capture"][f"row-{i:04}.json"]


def counter(data, k, value):
    lines = raw(data)["output"].splitlines()
    fields = lines[3].split("|")
    fields[k] = value
    lines[3] = "|".join(fields)
    raw(data)["output"] = "\n".join(lines) + "\n"


class Archive(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.data = r.capture()
        cls.result = r.replay(cls.data)

    def test_report(self):
        out = StringIO()
        with redirect_stdout(out):
            r.render(self.result)
        self.assertEqual(out.getvalue(), (r.HERE / "Slot33.md").read_text(encoding="utf-8"))

    def test_arms_and_pairs(self):
        rows = {tuple(raw(self.data, i)["key"]): launch(raw(self.data, i)) for i in range(288)}
        self.assertEqual(len(rows), 288)
        splits = set()
        self.assertEqual(set(self.result["cells"]), set(r.LABELS))
        for name, cell in self.result["cells"].items():
            shape, engine = name.split("/")
            arms = {}
            for side in ("base38b", "balance39c"):
                for arm in ("give", "direct", "matched"):
                    batch = [rows[n, shape, engine, side, arm] for n in range(1, 13)]
                    arms[side, arm] = batch
                    actual = cell["absolute"][side + "/" + arm]
                    for field in batch[0]:
                        self.assertEqual(actual[field]["raw"], [x[field] for x in batch])
                    for clock in ("elapsed", "pending"):
                        self.assertEqual(actual[clock + "_limited"], list(range(1, 13)))
            for arm in ("give", "direct", "matched"):
                result = cell["builds"][arm]
                self.check_pair(result, arms["balance39c", arm], arms["base38b", arm])
                self.assertFalse(result["ratio"]["flag"])
                if result["ratio"]["orderSplit"]:
                    splits.add((name, arm))
            give = cell["builds"]["give"]
            self.assertFalse(give["ratio"]["possibleSlowdown"])
            self.assertLess(give["ratio"]["low"], 1)
            self.assertGreater(give["ratio"]["high"], 1)
            for delta in give["bytes"]["raw"]:
                self.assertAlmostEqual(delta, -56, delta=0.001)
            for side in ("base38b", "balance39c"):
                for ref in ("matched", "direct"):
                    self.check_pair(cell["give_over"][side + "/" + ref], arms[side, "give"], arms[side, ref])
        self.assertEqual(splits, {("asset-held/jit", "matched"), ("both-held/jit", "matched"),
                                  ("both-held/jit", "direct"), ("both-held/aot", "give")})

    def check_pair(self, result, numerator, denominator):
        for field, label in (("ns", "ratio"), ("cpu_ns", "cpuRatio")):
            stats = result[label]
            values = [a[field] / b[field] for a, b in zip(numerator, denominator, strict=True)]
            lo, hi = sorted(values)[2], sorted(values)[9]
            odd, even = median(values[::2]), median(values[1::2])
            self.assertEqual(stats["raw"], values)
            self.assertEqual(stats["median"], median(values))
            self.assertEqual((stats["low"], stats["high"]), (lo, hi))
            self.assertEqual((stats["odd"], stats["even"]), (odd, even))
            self.assertEqual(stats["orderSplit"], min(odd, even) < 1 < max(odd, even))
            self.assertEqual(stats["possibleSlowdown"], hi >= 1.05)
            self.assertEqual(stats["flag"], not 0.95 < median(values) < 1.05 and (lo > 1 or hi < 1))
            self.assertEqual(stats["signs"], [sum(x < 1 for x in values), values.count(1),
                                               sum(x > 1 for x in values)])
        for field, label in (("ns", "ns"), ("managed_bytes", "bytes")):
            self.assertEqual(result[label]["raw"], [a[field] - b[field] for a, b in
                                                  zip(numerator, denominator, strict=True)])

    def test_invalid_observations(self):
        for name, edit in {
            "missing launch": lambda a: a["capture"].pop("row-0287.json"),
            "other arm": lambda a: raw(a).update(key=raw(a, 1)["key"]),
            "manifest": lambda a: a["manifest"].update(cold="0" * 64),
            "receipt": lambda a: a.update(receipt=a["receipt"] + " "),
            "hold": lambda a: a["capture"]["reservation.json"].update(hold="f" * 64),
            "time reversed": lambda a: raw(a, 2).update(utc=raw(a)["utc"]),
            "failed process": lambda a: raw(a).update(code=1),
            "stderr": lambda a: raw(a).update(error="failure"),
            "missing digest": lambda a: raw(a).update(output="\n".join(raw(a)["output"].splitlines()[:-1]) + "\n"),
            "elapsed clock": lambda a: raw(a).update(output=raw(a)["output"].replace("1000000000|", "1000000|", 1)),
            "no elapsed time": lambda a: counter(a, 0, "0"),
            "negative allocation": lambda a: counter(a, 3, "-1"),
            "missing host snapshot": lambda a: a["capture"].pop("before-1.json"),
        }.items():
            with self.subTest(name=name), self.assertRaises(ValueError):
                damaged = deepcopy(self.data)
                edit(damaged)
                r.report(damaged, r.PIN, r.RESERVATION, r.RECEIPT, COLD)

    def test_changed_valid_observation(self):
        damaged = deepcopy(self.data)
        wall = int(raw(damaged)["output"].splitlines()[3].split("|")[0])
        counter(damaged, 0, str(wall + 4096))
        with self.assertRaisesRegex(ValueError, "summary pin"):
            r.replay(damaged)

    def test_cold_admission(self):
        cold = json.loads(gzip.decompress(COLD.read_bytes()))
        checks, outputs = cold["checks"], cold["outputs"]
        self.assertEqual(sum(map(len, checks.values())), 148)
        stage33.check_rows(checks, outputs)
        changed = deepcopy(checks)
        changed["balance39c/jit"][0]["args"] = []
        with self.assertRaises(ValueError):
            stage33.check_rows(changed, outputs)
        key = checks["base38b/aot"][0]["stdout"]
        with self.assertRaisesRegex(ValueError, "stdout"):
            stage33.check_rows(checks, {**outputs, key: outputs[key] + " "})


if __name__ == "__main__":
    r.guard()
    unittest.main()
