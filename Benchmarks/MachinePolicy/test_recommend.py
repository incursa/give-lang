"""Synthetic controls for policy selection. No archived timings or native tools needed."""
from copy import deepcopy
import json
from types import SimpleNamespace
import unittest

if __package__:
    from . import recommend as policy
else:
    import recommend as policy


def fixture():
    # Stub identities and work for parsing only. The scores deliberately change on holdout.
    zeros = dict(case="zeros", chunks=2048, literals=1, inputSha256=policy.INPUTS["zeros"],
                 decisionSha256=policy.PTHREADS["zeros"], archiveSha256="a" * 64, rows=[])
    for block in range(5):
        zeros["rows"].append(dict(schedule="pthreads", workers=8, block=block, process_ns=1))
        for schedule in policy.SCHEDULES:
            for width in (2, 7):
                fast = ("owned", 7) if block < 3 else ("rolling", 2)
                elapsed = 1_000_000 if (schedule, width) == fast else 2_000_000
                cpu = 1 if (schedule, width) == ("window", 2) else 4
                m = dict(encode_ticks=elapsed, frequency=10**9, cpu_ms=cpu,
                         skipped_deflate=2047, inline_kernels=1, dispatched_kernels=2048)
                r = dict(track="B", mode="cil", cuts="pthreads", scheduler="cil-stream",
                         schedule=schedule, workers=width, window=64, zlib="synthetic",
                         input_sha256=zeros["inputSha256"], output_sha256=zeros["archiveSha256"],
                         decisions_sha256=zeros["decisionSha256"], verified=True, chunks=2048,
                         unique=1, duplicates=2047, compressions=1, input_bytes=65536, output_bytes=42,
                         peak_workers=1, byte_limit=4096, metrics=m)
                zeros["rows"].append(dict(schedule=schedule, workers=width, block=block,
                                          process_ns=9_000_000, encode_ns=elapsed, result=r))
    pins = {k: "b" * 64 for k in ("Dedup.dll", "DedupRules.dll", "pthreads", "rolling.py")}
    return dict(schema="monad.stream-comparison.v1", track="B", reference=policy.PIN, seed=1,
                host="test", machine="test", cpus=8, sdk="test", runtimes=["test"],
                zlib="synthetic", timing="test", sha256=pins, runs=[zeros])


def replay(report, limit=8):
    args = SimpleNamespace(profile="profile", machine="host", holdout=2, limit=limit, cpu_price=[0, 1])
    return policy.replay(report, args)


class PolicyTests(unittest.TestCase):
    def test_split_usage_and_prices(self):
        data = fixture()
        output = replay(data)
        self.assertEqual(output["trainingBlocks"], [0, 1, 2])
        self.assertEqual(output["holdoutBlocks"], [3, 4])
        work = output["workloads"][0]
        self.assertEqual(work["trainingCpuNs"], 87_000_000)
        self.assertEqual(work["holdoutCpuNs"], 58_000_000)
        wall, priced = work["recommendations"]
        self.assertEqual(wall["recommended"], dict(schedule="owned", workers=7))
        self.assertEqual(priced["recommended"], dict(schedule="window", workers=2))
        self.assertEqual(wall["bestHeldOut"], dict(schedule="rolling", workers=2))
        self.assertEqual(wall["regretNs"], 1_000_000)
        self.assertEqual(len(wall["bySchedule"]), 4)
        self.assertEqual(len(wall["candidates"]), 8)
        self.assertTrue(wall["stable"])
        data["runs"][0]["rows"].reverse()
        self.assertEqual(output, replay(data))

    def test_no_holdout_leakage(self):
        data = fixture()
        before = replay(data)["workloads"][0]["recommendations"]
        for row in data["runs"][0]["rows"]:
            if row["block"] >= 3 and row["schedule"] == "owned":
                row["encode_ns"] = row["result"]["metrics"]["encode_ticks"] = 1
                row["result"]["metrics"]["cpu_ms"] = 0.01
        after = replay(data)["workloads"][0]["recommendations"]
        for a, b in zip(before, after):
            for k in ("recommended", "lowestScore", "leaveOneBlockOut", "stable", "bySchedule"):
                self.assertEqual(a[k], b[k])
            self.assertNotEqual(a["bestHeldOut"], b["bestHeldOut"])

    def test_budget_and_uncertainty(self):
        for result in replay(fixture(), 6)["workloads"][0]["recommendations"]:
            self.assertEqual(result["recommended"]["workers"], 2)
            self.assertEqual(result["bestHeldOut"]["workers"], 2)
        with self.assertRaises(ValueError):
            replay(fixture(), 1)
        summary = {("owned", 7): dict(scoreNs=10, madNs=2), ("window", 2): dict(scoreNs=12)}
        self.assertEqual(policy.choose(summary, summary), (("owned", 7), ("window", 2)))
        stats = policy.stats([(10, 30, 1), (20, 10, 1), (30, 10, 1)], 1)
        self.assertEqual(stats["scoreNs"], 40)
        self.assertNotEqual(stats["scoreNs"], stats["elapsedNs"] + stats["cpuNs"])
        self.assertEqual(stats["madNs"], 0)
        data = fixture()
        for row in data["runs"][0]["rows"]:
            if row["schedule"] == "owned" and row["workers"] == 7 and row["block"] == 0:
                row["encode_ns"] = row["result"]["metrics"]["encode_ticks"] = 8_000_000
        picked = replay(data)["workloads"][0]["recommendations"][0]
        self.assertFalse(picked["stable"])
        self.assertEqual(sorted(v["votes"] for v in picked["leaveOneBlockOut"]), [1, 2])

    def test_bad_matrices(self):
        for mutation in ("missing", "duplicate", "short", "repeated-case", "mixed-machine"):
            data = fixture()
            rows = data["runs"][0]["rows"]
            if mutation == "missing":
                rows.pop()
            elif mutation == "duplicate":
                rows.append(rows[1])
            elif mutation == "short":
                rows[:] = [r for r in rows if r["block"] != 4]
            elif mutation == "repeated-case":
                data["runs"].append(deepcopy(data["runs"][0]))
            else:
                rows[2]["machine"] = "other"
            with self.subTest(mutation=mutation), self.assertRaises(ValueError):
                replay(data)

    def test_bad_measurements(self):
        for field, value in (("peak_workers", 3), ("workers", True), ("mode", "cs"),
                             ("schedule", "window"), ("input_sha256", "0" * 64),
                             ("verified", 1), ("compressions", 0), ("profile", "other"),
                             ("skipped_deflate", 0), ("dispatched_kernels", 1),
                             ("frequency", 0), ("cpu_ms", 0), ("cpu_ms", float("nan"))):
            data = fixture()
            result = data["runs"][0]["rows"][1]["result"]
            target = result["metrics"] if field in result["metrics"] else result
            target[field] = value
            with self.subTest(field=field), self.assertRaises(ValueError):
                replay(data)
        with self.assertRaises(ValueError):
            json.loads('{"block":0,"block":1}', object_pairs_hook=policy.unique)


if __name__ == "__main__":
    unittest.main()
