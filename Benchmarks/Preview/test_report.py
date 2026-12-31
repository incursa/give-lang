"""Offline release checks. No benchmark executables, package caches or browser needed."""
import copy
import gzip
import json
from pathlib import Path
import shutil
from statistics import median
from tempfile import TemporaryDirectory
import unittest

import audit
import evidence
import diagnose
import diagnostics
import retest_dense
import empty_stage
import launches
import metrics
import report
import release_repeat
import period_pair
import survey
import survey_repeat

ROOT = evidence.HERE / "evidence"


class Statistics(unittest.TestCase):
    def test_portfolio_rules(self):
        def vote(i, pair):
            return dict(group="JIT", family=str(i), meets=pair, limit=1.10)

        def jit(items):
            return next(r for r in report.coverage(items) if r["group"] == "JIT")

        good = [vote(i, [True, True]) for i in range(4)]
        self.assertEqual(jit([])["status"], "Unmeasured")
        self.assertEqual(jit(good)["status"], "Insufficient")
        self.assertEqual(jit(good + [vote(4, [False, False])])["status"], "Met")
        self.assertEqual(jit(good + [vote(4, [False, False]), vote(5, [False, False])])["status"], "Missed")
        split = good[:3] + [vote(3, [False, True]), vote(4, [True, False])]
        self.assertEqual(jit(split)["status"], "Inconclusive")
        with self.assertRaises(ValueError):
            jit(good + [good[0]])
        with self.assertRaises(ValueError):
            jit([good[0] | dict(limit=1.25)])

    def test_colors(self):
        for a, label in ((0, "better"), (89, "better"), (90, "within"), (110, "within"), (111, "worse")):
            self.assertEqual(report.classify(a, 100, "less"), label)
        self.assertEqual(report.classify(111, 100, "more"), "better")
        self.assertEqual(report.classify(0, 0, "less"), "missing")
        self.assertEqual(report.classify(2, 1, "none"), "missing")
        self.assertIsNone(report.ratio(1, 0))

    def test_tails(self):
        self.assertNotIn("p95", metrics.summary([1] * 99))
        self.assertNotIn("p99", metrics.summary([1] * 999))
        self.assertEqual(metrics.summary(list(range(100, 0, -1)), "p95")["value"], 95)
        self.assertEqual(metrics.summary(list(range(1, 1001)), "p99")["value"], 990)
        self.assertFalse(metrics.summary([1, 1, 1])["noisy"])
        self.assertTrue(metrics.summary([1, 2, 1])["noisy"])
        with self.assertRaises(ValueError):
            metrics.summary([1, float("nan")])

    def test_safe_embedding(self):
        for bad in (b'{"key":1,"key":1}', b'[Infinity]', b'[-Infinity]', b'[NaN]'):
            with self.assertRaises(ValueError):
                evidence.parse(bad)
        html = report.render({"example": "</script><script>bad()"})
        self.assertNotIn("<script>bad()", html)


class Release(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.runs, cls.comparisons = evidence.load(ROOT)
        cls.preview = cls.runs["preview-a"]
        cls.data = report.assemble(cls.runs, cls.comparisons)

    def test_integrated_capture(self):
        # A different release revision, identical acquisition drivers and
        # workload families. No earlier diagnostic launch enters this report.
        folder = ROOT.parent / "release-evidence"
        replay = report.build(folder)
        self.assertEqual(replay["work"], self.data["work"])
        self.assertEqual([len(c) for c in replay["controls"]], [118, 118])
        self.assertNotIn("diagnostics", replay)
        self.assertNotIn("survey", replay)
        self.assertNotIn("repeat", self.data)
        self.assertNotIn("period", self.data)
        self.assertEqual(set(replay["repeat"]["emptyNs"]), {"full-interpreter", "full-cil",
                                                          "take10-interpreter", "take10-cil"})
        self.assertEqual(len(replay["period"]["rows"]), 15)
        self.assertEqual(set(f["group"] for f in replay["period"]["families"]), {"AOT", "JIT", "Native", "RSS", "Wasm"})
        self.assertEqual(len(replay["rows"]), len(self.data["rows"]))
        for expected, actual in zip(self.data["rows"], replay["rows"], strict=True):
            for key in ("view", "family", "case", "workers", "metric", "direction", "source"):
                self.assertEqual(expected[key], actual[key])
            self.assertEqual(set(expected["captures"]), set(actual["captures"]))
            self.assertEqual(set(expected["changes"]), set(actual["changes"]))
        for arm, original in self.runs.items():
            run = evidence.Run(folder / arm)
            self.assertEqual(replay["runs"][arm]["launches"]["count"], 860)
            self.assertEqual(len(evidence.check_pair(original, run)), 118)
            if not original.preview:
                self.assertEqual(run.meta["archive"], original.meta["archive"])
                self.assertEqual(run.revision, original.revision)
                continue
            self.assertEqual(run.revision, "82371e06f5bf3cbec84e5749ab8cd8cee6db2c8d")
            self.assertEqual(run.meta["archive"], "c13f78f8887424134f3d43ba58c48286f169180a244253fe083a49432de49f60")
            self.assertEqual(original.release, run.release)
            self.assertEqual(original["domain"]["build"]["api"], run["domain"]["build"]["api"])
            self.assertEqual(original["editor"]["model"], run["editor"]["model"])
            self.assertEqual(original["demand"]["plans"], run["demand"]["plans"])
            for key in ("module", "package"):
                self.assertEqual(original["service"]["build"][key], run["service"]["build"][key])
            # The generated rules, runtime and plan agree with the earlier
            # one-library swap. Host rebuilds and relinks have their own pins.
            follow_up = diagnostics.load(ROOT, "dense-" + arm)["files"]["new"]
            actual = diagnostics.load(folder / "launches", arm)["files"]["ScoreMore/tmp/more/verified.json"]["inputs"]
            for part in ("dense/plan.json", "dense/rules/api.json", "dense/rules/NativeRules.dll",
                         "dense/rules/Monad.Runtime.dll", "Dense-jit/NativeRules.dll", "Dense-jit/Monad.Runtime.dll",
                         "build-Dense-aot/bin/Dense/release_osx-arm64/NativeRules.dll",
                         "build-Dense-aot/bin/Dense/release_osx-arm64/Monad.Runtime.dll"):
                self.assertEqual(actual["tmp/more/" + part], follow_up[part])
        html = report.render(replay)
        self.assertNotIn("/Users/", html)
        self.assertNotIn("fetch(", html)
        self.assertEqual(json.loads(html.split('id="data">', 1)[1].split("</script>", 1)[0]), replay)

    def test_retest_identity_and_work(self):
        evidence_dir = ROOT.parent / "release-evidence"
        runs, _ = evidence.load(evidence_dir)
        data = (evidence_dir / "repeat.json.gz").read_bytes()
        self.assertEqual(evidence.digest(data), "2bf385cad794a71d0503767216e952bc3f50601fa8f1dc4e3f0b2f5230aaf4e2")
        doc = evidence.parse(gzip.decompress(data))
        self.assertEqual(len(doc["stages"]), 36)
        self.assertEqual(len(doc["processes"]), 136)
        replay = release_repeat.check(doc, runs)
        self.assertEqual(replay["bytes"], {"cil": 464, "interpreter": 504})
        for result in [*replay["emptyNs"].values(), *replay["jqNs"].values()]:
            self.assertTrue(all(0.97 < r < 1.03 for r in result["ratios"]))
        for move in (
            lambda d: d["controls"]["baseline-a"].update(input="0"*64),
            lambda d: d["stages"][0].update(count=0),
            lambda d: d["stages"][1]["plans"][0].update(image="1"*64),
            lambda d: d["stages"][2]["batches"][-1].update(allocated=65536),
            lambda d: d["stages"][5]["batches"].pop(),
            lambda d: d["processes"][0].update(output="0"),
            lambda d: d["processes"][3].update(cpu_ns=1),
            lambda d: d["processes"].reverse(),
        ):
            bad = copy.deepcopy(doc)
            move(bad)
            with self.assertRaises(ValueError):
                release_repeat.check(bad, runs)

    def test_period_pair(self):
        data = (ROOT.parent / "release-evidence/period.json.gz").read_bytes()
        self.assertEqual(evidence.digest(data), "733c6fa12a45704cae78971d272a72a462c83f9845283c49f95cff4f302892d7")
        doc = evidence.parse(gzip.decompress(data))
        result = period_pair.check(doc)
        self.assertEqual(len(result["rows"]), 15)
        self.assertEqual(result["lowering"]["numeric"]["readySlots"], [])
        self.assertEqual(result["targets"][0]["name"], "First result p95")
        for r in result["rows"]:
            self.assertEqual(r["changes"].keys(), r["captures"]["baseline-a"].keys())
            for k, changes in r["changes"].items():
                for name, change in zip(("a", "b"), changes, strict=True):
                    baseline = r["captures"]["baseline-" + name][k]["value"]
                    current = r["captures"]["preview-" + name][k]["value"]
                    self.assertEqual(change["ratio"], current / baseline if baseline else None)
        for move in (
            lambda d: d["sources"].update({"Domain/measure.py": "0"*64}),
            lambda d: d["revisions"].update(preview="1"*40),
            lambda d: d["combined"].update({"GiveNumeric.wasm": "1"*64}),
            lambda d: d["runs"]["preview-b"].update(started=d["runs"]["baseline-a"]["started"]),
            lambda d: d["runs"]["baseline-b"]["build"].update(controlDll="0"*64),
            lambda d: d["runs"]["preview-a"]["compute"]["mixed"]["engines"]["wasm"].update(statusSum=0),
            lambda d: d["runs"]["preview-a"]["batch"]["engines"]["jit"].pop(),
            lambda d: d["runs"]["preview-a"]["startup"]["engines"]["aot"].pop(),
        ):
            bad = copy.deepcopy(doc)
            move(bad)
            with self.assertRaises(ValueError):
                period_pair.check(bad)

    def test_coverage(self):
        self.assertEqual([len(rows) for rows in self.comparisons], [118, 118])
        self.assertEqual(len(self.data["rows"]), 405)
        self.assertEqual(sum(bool(r["changes"]) for r in self.data["rows"]), 243)
        self.assertEqual({(r["group"], r["family"]) for r in self.data["families"]}, {
            ("AOT", "Period"), ("JIT", "CPU pair"), ("JIT", "Period"), ("Native", "Period"),
            ("RSS", "Calendar"), ("RSS", "Period"), ("RSS", "PARSEC"),
            ("Service", "Calendar"), ("Wasm", "Period")})
        self.assertEqual(len(self.data["targets"]), 11)
        for r in self.data["rows"]:
            for capture in r["captures"]:
                self.assertTrue(set(r["source"].split(" + ")) <= self.runs[capture].data.keys())
            for key, changes in r["changes"].items():
                for event, suffix in zip(changes, "ab", strict=True):
                    old = r["captures"]["baseline-" + suffix][key]["value"]
                    new = r["captures"]["preview-" + suffix][key]["value"]
                    self.assertEqual(event["ratio"], None if not old else new / old)
                    self.assertEqual(event["band"], report.classify(new, old, r["direction"]))
        for target in self.data["families"]:
            for case in target["cases"]:
                r = self.data["rows"][case["index"]]
                self.assertEqual(r["family"], target["family"])
                key = case["engine"]
                for x, suffix in zip(case["ratios"], "ab", strict=True):
                    values = r["captures"]["preview-" + suffix]
                    ref = {"aot": "csAot", "wasm": "cWasm"}.get(key, "ref")
                    if target["group"] == "Native":
                        ref = "ref"
                    self.assertEqual(x, values[key]["value"] / values[ref]["value"])

    def test_overview(self):
        data = self.data["overview"]
        self.assertEqual(data["absolute"], dict(total=11, met=11, missed=0, split=0))
        self.assertEqual(data["service"], dict(total=3, met=2, missed=0, split=1))
        self.assertEqual({c["group"]: c["needed"] for c in data["coverage"]},
                         dict(JIT=3, AOT=4, Native=4, Wasm=4, RSS=2))
        p = data["process"]
        self.assertEqual(len(p["excluded"]), 17)
        self.assertEqual(p["aot"]["cases"], dict(better=9, within=4, worse=16, split=1))
        self.assertEqual(p["aot"]["bands"], dict(better=3, within=1, worse=5, split=1))
        self.assertEqual(p["jit"]["bands"], dict(better=2, within=2, worse=6, split=0))
        for key, expected in (("aot", [1.083, 1.103]), ("jit", [2.618, 2.582])):
            m = p[key]
            self.assertEqual([round(x, 3) for x in m["ratios"]], expected)
            self.assertEqual((m["count"], m["baseline"], m["slower"]), (30, 28, 0))
            kept = [c["index"] for g in m["groups"] for c in g["cases"]]
            self.assertCountEqual(kept + [c["index"] for c in p["excluded"]],
                                  [i for i, r in enumerate(self.data["rows"]) if r["view"] == "Process"])
            for g in m["groups"]:
                for c in g["cases"]:
                    r = self.data["rows"][c["index"]]
                    self.assertNotIn("Direct host", r["case"])
                    self.assertEqual(c["ref"], "csAot" if key == "aot" and r["family"] == "Period" else "ref")

    def test_process_controls(self):
        row = copy.deepcopy(next(r for r in self.data["rows"] if r["view"] == "Process"))
        b = row["captures"]["preview-b"]
        aot = b.pop("aot")
        p = report.processes([row])
        self.assertEqual(p["jit"]["count"], 0)
        self.assertEqual(p["aot"]["ratios"], [None, None])
        b["aot"] = aot
        b["ref"]["value"] = 0
        with self.assertRaises(ValueError):
            report.processes([row])
        b["ref"]["value"] = 1
        b["ref"]["n"] += 1
        with self.assertRaises(ValueError):
            report.processes([row])

    def test_raw_launches(self):
        for run in self.runs.values():
            self.assertEqual(launches.verify(run)["count"], 860)
        raw = evidence.parse(gzip.decompress((ROOT / "launches/preview-a.json.gz").read_bytes()))
        raw["files"]["Rollup/tmp/rollup/provenance.json"]["launches"][-1]["ns"] += 100
        with self.assertRaises(ValueError):
            launches.check(raw, self.preview)

    def test_diagnostic_runs(self):
        def load(name):
            return evidence.parse(gzip.decompress((ROOT / (name + ".json.gz")).read_bytes()))

        empty = load("empty-stage")
        values = empty_stage.check(empty, ROOT)
        self.assertTrue(all(values[name] > 0 for name in evidence.ORDER))
        for path in ("plan", "image", "runtime", "count"):
            changed = copy.deepcopy(empty)
            changed["launches"][0][path] = "different"
            with self.subTest(path=path), self.assertRaises(ValueError):
                empty_stage.check(changed, ROOT)
        empty["launches"][0]["batches"][-1]["allocated"] += 1
        with self.assertRaises(ValueError):
            empty_stage.check(empty, ROOT)

        for name in ("preview-a", "preview-b"):
            doc = load("diagnosis-" + name)
            self.assertEqual(doc["arm"], name)
            values = diagnose.check(doc, ROOT)
            self.assertEqual(set(values), {"1", "65536", "4194304", "T1", "T3"})
            for case in ("1", "T3"):
                changed = copy.deepcopy(doc)
                next(s for s in changed["samples"] if s["case"] == case)["result"] = "{}"
                with self.subTest(case=case), self.assertRaises(ValueError):
                    diagnose.check(changed, ROOT)
            doc["files"]["dense-aot"] = "0"*64
            with self.assertRaises(ValueError):
                diagnose.check(doc, ROOT)

    def test_dense_follow_up(self):
        result = diagnostics.compare(ROOT)
        self.assertEqual(result["denseRevisions"]["original"], self.preview.revision)
        self.assertEqual(result["denseRevisions"]["revision"], "9a1694fb9fb52355dc7dfbd3e2010707e934e498")
        self.assertEqual(result["denseRevisions"]["image"],
                         "35c93f8609db2ddd60ffe51517b32aba43aafe3a9ef1e3319b81520a6657d400")
        self.assertLess(result["denseRevisions"]["assemblyBytes"]["new"], result["denseRevisions"]["assemblyBytes"]["old"])
        for name in ("preview-a", "preview-b"):
            for engines in result["denseResources"][name].values():
                self.assertEqual(set(engines), set(retest_dense.ENGINES))
                self.assertTrue(all(stats["n"] == 9 for group in engines.values() for stats in group.values()))
            doc = diagnostics.load(ROOT, "dense-" + name)
            repeat = diagnostics.load(ROOT, "startup-" + name)
            for engine in ("old-aot", "new-aot"):
                stats = result["denseStartup"][name][engine]
                self.assertTrue(all(s["n"] == 100 for s in stats.values()))
            for change in (lambda d: d["samples"].pop(),
                           lambda d: d["binaries"].update({"old-aot": "0"*64}),
                           lambda d: d["samples"][10].update(case="65536"),
                           lambda d: d["samples"][0].update(result="{}")):
                other = copy.deepcopy(repeat)
                change(other)
                with self.assertRaises(ValueError):
                    retest_dense.check_startup(other, doc)
            for change in (lambda d: d["samples"].pop(),
                           lambda d: d["samples"][0].update(result="{}"),
                           lambda d: d["files"]["new"].update({"Dense-jit/Dense.dll": "0"*64}),
                           lambda d: d["files"]["new"].update({"dense/plan.json": "0"*64}),
                           lambda d: d["files"]["new"].update({retest_dense.AOT_INPUT + "NativeRules.dll": "0"*64})):
                other = copy.deepcopy(doc)
                change(other)
                with self.assertRaises(ValueError):
                    retest_dense.check(other, ROOT)

    def test_survey(self):
        reports = survey.compare(ROOT)
        panel = report.history_panel(ROOT)
        self.assertTrue(reports["publicSubset"])
        self.assertTrue(panel["publicSubset"])
        self.assertEqual(len(panel["rows"]), 585)
        self.assertEqual(len({r["id"].split("/")[0] for r in panel["rows"]}), 26)
        self.assertNotIn("taskbench", json.dumps(panel).lower())
        self.assertEqual(panel["repeated"], [r["id"] for r in reports["repeatedIncreases"]])
        for row in panel["rows"]:
            self.assertEqual(row["id"], row["a"]["id"])
            self.assertEqual(row["id"], row["b"]["id"])
            for suffix in "ab":
                self.assertEqual(median(row["samples"]["baseline-" + suffix]), row[suffix]["before"])
                self.assertEqual(median(row["samples"]["preview-" + suffix]), row[suffix]["after"])
        for key in "ab":
            self.assertEqual(len(reports[key]["rows"]), 585)
            self.assertEqual(reports[key]["summary"]["descriptive"], 159)
            self.assertEqual(reports[key]["baseline"]["source_revision"], self.runs["baseline-" + key].revision)
            self.assertEqual(reports[key]["candidate"]["source_revision"], self.runs["preview-" + key].revision)
        doc = survey.read(ROOT, "preview-a")
        for change in (lambda d: d["snapshot"].update(schema="give.history.v1"),
                       lambda d: d["commands"][0].update(code=2),
                       lambda d: d["commands"].pop(),
                       lambda d: d["snapshot"]["series"]["metrics"][0]["samples"].pop(),
                       lambda d: d["summaries"].pop("tmp/survey/compiler.out")):
            changed = copy.deepcopy(doc)
            change(changed)
            with self.assertRaises(ValueError):
                survey.check(changed, self.preview.meta)
        with self.assertRaises(ValueError):
            survey.check(doc, self.runs["baseline-a"].meta)

    def test_public_survey_archives(self):
        # Pin the public copies independently of the full local capture format.
        pins = {
            "baseline-a": "27dd42ab3c54e42e1795cc3af39e2c523b194482e856b0c0e950beaae3b5313f",
            "preview-a": "5a4f42e119220834db2f75815b791fdb0d1a85f8f8dddcc56fce117d23403563",
            "preview-b": "a8fb5c299e5767c834f6e93f32a5998994e2982147223ae495b5a2a4283b7f06",
            "baseline-b": "cbb3ba18af44a35770e21c4925411c30c9567a7092387701acbdf150ab73bea9",
        }
        for name in evidence.ORDER:
            doc = survey.read(ROOT, name)
            self.assertEqual(doc["snapshot"]["schema"], survey.PUBLIC_SCHEMA)
            self.assertEqual(len(doc["commands"]), 52)
            self.assertFalse(survey.TASK_COMMANDS.intersection(r["name"] for r in doc["commands"]))
            payload = survey.history.canonical(doc)
            self.assertNotIn(b"taskbench", payload.lower())
            self.assertEqual(evidence.digest(payload), pins[name])

    def test_scan_and_copy_repeats(self):
        doc = survey.read(ROOT, "repeat")
        runs = survey_repeat.check(doc, ROOT)
        for arm in evidence.ORDER:
            self.assertEqual(set(runs[arm]), {"scanMs", "4096", "98304", "1048576"})
            for series in runs[arm].values():
                self.assertEqual(len(series["processes"]), 17)
                self.assertEqual(series["median"], sorted(series["processes"])[8])
        for change in (lambda d: d["repeats"].pop(),
                       lambda d: d["repeats"][1].update(arm="preview-b"),
                       lambda d: d["originals"]["baseline-a"].update(d["originals"]["preview-a"]),
                       lambda d: d["repeats"][2]["copy"].update(assembly="0"*64),
                       lambda d: d["repeats"][3]["copy"].update(driver="1"*64),
                       lambda d: d["repeats"][4]["copy"]["checks"][0].update(content="0"*64),
                       lambda d: d["repeats"][4]["copy"]["checks"][1].update(single=0),
                       lambda d: d["repeats"][4]["copy"]["samples"][4].update(checksum=0),
                       lambda d: d["repeats"][5]["copy"]["samples"][-1].update(total=0),
                       lambda d: d["repeats"][6]["frame"]["samples"][0]["pairs"].pop(),
                       lambda d: d["repeats"][7]["frame"]["samples"][2].update(allocated=0)):
            changed = copy.deepcopy(doc)
            change(changed)
            with self.assertRaises(ValueError):
                survey_repeat.check(changed, ROOT)

    def test_reject_changed_capture(self):
        with TemporaryDirectory() as tmp:
            dst = Path(tmp) / "baseline-a"
            shutil.copytree(ROOT / "baseline-a", dst)
            data = dst / "resources.json.gz"
            saved = data.read_bytes()
            data.write_bytes(saved[:-1])
            with self.assertRaisesRegex(ValueError, "Changed evidence"):
                evidence.Run(dst)
            data.write_bytes(saved)
            with self.assertRaisesRegex(ValueError, "Overlapping"):
                evidence.Run(dst, self.preview)
            data.unlink()
            with self.assertRaisesRegex(ValueError, "Missing"):
                evidence.Run(dst)

    def test_changed_work(self):
        for label, fn, change in (
            ("domain", audit.domain, lambda d: d["compute"]["mixed"]["engines"]["wasm"].update(statusSum=0)),
            ("domain", audit.domain, lambda d: d["compute"]["valid"]["engines"].pop("jit")),
            ("domain", audit.domain, lambda d: d["startup"]["engines"]["aot"].pop()),
            ("domain", audit.domain, lambda d: d["startup"].update(expected="0"*64)),
            ("service", audit.calendar, lambda d: d["bulk"]["counts"].update(Publish=0)),
            ("service", audit.calendar, lambda d: d["paced"]["counts"].update(Header=1)),
            ("service", audit.calendar, lambda d: d["paced"]["samples"][0]["latencyNs"].pop()),
            ("service", audit.calendar, lambda d: d["paced"]["samples"][0]["scheduleLagNs"].__setitem__(0, 10**12)),
            ("service", audit.calendar, lambda d: d["direct"][1].update(trial=0)),
            ("demand", audit.stream_work, lambda d: d["controls"]["dormant"].update(error="fault")),
            ("demand", audit.stream_work, lambda d: d["samples"][0].update(bytes=2**30)),
            ("editor", audit.project, lambda d: d["warm"]["samples"][0].update(unrelatedRebinds=1)),
            ("editor", audit.project, lambda d: d["editor"]["completionMs"].pop()),
            ("cpu", audit.cpu, lambda d: d["samples"][0]["raw"].update(checksum=0)),
            ("scaling", audit.scaling, lambda d: d["samples"][0].update(regionMs=10**6)),
            ("ninja", lambda d: audit.ninja(d, False), lambda d: d["histories"][0]["steps"][0]["events"].pop()),
            ("multi", lambda d: audit.ninja(d, True), lambda d: d["histories"][0]["steps"][0]["disk"].update(low="8")),
        ):
            data = copy.deepcopy(self.preview[label])
            change(data)
            with self.subTest(label=label), self.assertRaises(ValueError):
                fn(data)

    def test_identity_and_streams(self):
        for changed in ("input", "host", "runtime", "stage", "demand", "warmup"):
            other = copy.deepcopy(self.preview)
            with self.subTest(changed=changed), self.assertRaises(ValueError):
                if changed == "input":
                    other.score["rows"][0]["input_sha256"] = "0" * 64
                elif changed == "host":
                    other.score["host"]["cpu"] += "!"
                elif changed == "runtime":
                    other.score["runtime"] += "!"
                elif changed == "stage":
                    other["stage1"]["cases"][0]["interpretedCalls"] += 1
                elif changed == "demand":
                    other["stage2"]["cases"][-1]["expectedCalls"] += 1
                else:
                    other["jq"]["cases"][0]["samples"][0]["warmup"] = False
                audit.streams(other)
                evidence.check_pair(self.preview, other)

    def test_offline(self):
        html = report.render(self.data)
        self.assertEqual(html, report.render(self.data))
        self.assertNotIn("<!--OBSERVATIONS-->", html)
        self.assertNotIn("<script src=", html)
        self.assertNotIn("fetch(", html)
        self.assertNotIn("/Users/", html)
        raw = html.split('id="data">', 1)[1].split("</script>", 1)[0]
        self.assertEqual(json.loads(raw), self.data)


if __name__ == "__main__":
    unittest.main()
