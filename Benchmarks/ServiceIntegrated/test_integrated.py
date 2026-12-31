"""Lightweight offline checks. No services, SDK queries, host locks or measurements."""
import copy
import os
from pathlib import Path
from tempfile import TemporaryDirectory
from datetime import datetime, timedelta, timezone
from functools import lru_cache
import unittest
from unittest.mock import patch

from admission import DRIVERS, PLANS, RUNTIME, anchor, shared, validate_checks, verify_image, verify_ordinary
from integrate import check_reservation, replay, validate_records
from protocol import (BUILDS, HOLD, IDS, ORDERS, check_schedule, closed, quote,
                      run, summarize, validate_row)


@lru_cache(None)
def output(mode, rt, variant, arm):
    result = (closed.oracle(mode) if variant == "closed" else quote.expected(mode))[0]
    zeros = ",".join(["0"] * 2048)
    reduced = (variant == "final" and arm == "give") or arm == "bound"
    batch = f"{(100 - reduced * 25) * 8192}|32|5|{(40 - reduced * 8) * 8192}"
    return "\n".join([quote.header(rt), result, "1000000000|1000000|500", *([batch] * 16),
                      zeros, zeros, run.sha(IDS)])


def rows(group):
    start = datetime(2026, 1, 1, tzinfo=timezone.utc)
    return [dict(key=list(k), utc=(start + timedelta(seconds=i)).isoformat(), code=0, error="",
                 output=output(k[1], k[2], k[3] if group == "ordinary" else "closed", k[-1]))
            for i, k in enumerate(ORDERS[group])]


class Integrated(unittest.TestCase):
    def test_shared_reservation(self):
        with TemporaryDirectory() as temp:
            root = Path(temp).resolve()
            lock, hold = root / "measure.lock", root / "HOLD"
            lock.touch()
            hold.write_text("reserved")
            configured = {"GIVE_LAB_LOCK": str(lock), "GIVE_LAB_HOLD": str(hold)}
            with patch("integrate.HOLD", hold), patch("integrate.ROOT", root / "private"):
                with patch.dict(os.environ, {}, clear=True), self.assertRaises(ValueError):
                    check_reservation(lock, hold)
                with patch.dict(os.environ, configured):
                    check_reservation(lock, hold)
                    with self.assertRaises(ValueError):
                        check_reservation(hold, lock)
                    with patch("integrate.ROOT", root), self.assertRaises(ValueError):
                        check_reservation(lock, hold)
                    with patch.dict(os.environ, GIVE_LAB_LOCK=str(hold)), self.assertRaises(ValueError):
                        check_reservation(hold, hold)
                    hold.unlink()
                    with self.assertRaises(ValueError):
                        check_reservation(lock, hold)

    def test_orders(self):
        check_schedule(ORDERS["ordinary"])
        with self.assertRaises(ValueError):
            check_schedule(tuple(reversed(ORDERS["ordinary"])))

    def test_measurements(self):
        for group, count, name in (("ordinary", 14, "final-give/signed-give"), ("closed", 6, "bound/open")):
            cells = summarize(group, rows(group))
            self.assertEqual(len(cells), count)
            for cell in cells:
                v = cell["pairs"][name]
                self.assertEqual(v["byOrder"], [.75, .75])
                self.assertEqual(v["bytes"]["raw"], [-8] * 12)
                self.assertEqual(v["cpuRatio"]["median"], 1)
                self.assertTrue(v["ratio"]["flag"])

    def test_damage(self):
        for group in ORDERS:
            sample = rows(group)
            key = ORDERS[group][0]
            for line in (0, 1, 2, 3, 19, 20, 21):
                lines = sample[0]["output"].splitlines()
                lines[line] = "0"
                with self.assertRaises(ValueError):
                    validate_row(group, dict(sample[0], output="\n".join(lines)), key)
            with self.assertRaises(ValueError):
                validate_row(group, sample[1], key)
            with self.assertRaises(ValueError):
                summarize(group, sample[:-1])
            with self.assertRaises(ValueError):
                validate_records(group, sample, [])
            sample[0]["utc"] = sample[1]["utc"]
            with self.assertRaises(ValueError):
                validate_records(group, sample, [dict(before=["cpu"], after=["cpu"])] * 12)

    def test_anchors(self):
        controls = {k: anchor(k)[1]["baseline"] for k in ("quote", "directory", "balance")}
        self.assertEqual(3 * sum(len(lines) for p in controls.values() for lines in p["controls"].values()), 2250)
        self.assertEqual(3 * sum(len(p["traces"]) for p in controls.values()), 126)
        data = dict(ordinary={v: copy.deepcopy(controls) for v in BUILDS}, closed=anchor("closed")[1])
        validate_checks(data)
        data["ordinary"]["final"]["balance"]["controls"]["jit"].pop()
        with self.assertRaises(ValueError):
            validate_checks(data)

    def test_common_artifact(self):
        prior = anchor("signed")[0]["builds"]
        fixtures = {}
        for version in BUILDS:
            old = prior["baseline" if version == "signed" else "candidate"]
            compiler = dict(old["quoteBuild"]["compiler"])
            if version == "final":
                compiler[RUNTIME] = "0" * 64
            projects, drivers = {}, {}
            for name, (_, program, svc) in DRIVERS.items():
                base = anchor(name)[0]["builds"]["baseline"]
                prefix = "attribution/" if name == "quote" else ""
                images = {rt: {k.split("/")[-1]: v for k, v in base["files"].items()
                               if k.startswith(prefix + rt + "/")} for rt in run.RUNTIMES}
                images["jit"][RUNTIME] = compiler[RUNTIME]
                images["jit"][svc] = old["files"]["latency/jit/" + svc]
                drivers[name] = dict(files=images, generated=base["generated"])
                project = "Quote" if name == "quote" else "extra"
                api = dict(assemblySha256=images["jit"][svc], runtimeSha256=compiler[RUNTIME], exports=[])
                route = projects.setdefault(project, dict(plan=PLANS[project], sources=[], api=api, routes={}))
                strategy, reason = "async-sequence", "sequential-int32"
                if name == "balance":
                    strategy, reason = (("async-independent", "independent-int-pair") if version == "final"
                                        else ("async-frame", "independent-admissions"))
                route["routes"][name.title()] = {"strategy": strategy, "reason": reason,
                                                  "async": {"callbackSites": 2 if name == "balance" else 3}}
            fixtures[version] = dict(compiler=compiler, projects=projects, drivers=drivers)
        verify_ordinary(fixtures)
        self.assertEqual(set(shared()["orders"]), {"ordinary", "closed"})
        for which in ("MatchedFlows.dll", RUNTIME):
            changed = copy.deepcopy(fixtures)
            changed["final"]["drivers"]["directory"]["files"]["jit"][which] = "wrong"
            with self.assertRaises(ValueError):
                verify_ordinary(changed)

    def test_replay_refuses_wrong_bundle_without_launch(self):
        path = quote.HERE / "slot20.json.gz"
        with patch("integrate.execute", side_effect=AssertionError("launch")):
            with self.assertRaisesRegex(ValueError, "archive SHA"):
                replay(path, "0" * 64, "0" * 64, "ordinary")
            with self.assertRaisesRegex(ValueError, "different study"):
                replay(path, run.digest(path), "0" * 64, "closed")

    def test_mixed_runtime(self):
        image = anchor("closed")[0]["images"]["companion"]
        with self.assertRaises(ValueError):
            verify_image(image, "Closed", "Quoting.dll", image["jit"]["Quoting.dll"], "wrong")


if __name__ == "__main__":
    if HOLD.exists():
        raise SystemExit("HOLD")
    unittest.main()
