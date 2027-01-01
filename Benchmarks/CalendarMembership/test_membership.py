"""Offline admission and simulated archive checks. No workload or reservation."""
from copy import deepcopy
import unittest
from unittest.mock import patch

import report32
from report32 import gate, s
from test_review import record


class Membership(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        checks, blocks = gate.schedule()
        inputs = dict(parent=gate.PARENT, tools=gate.tools(), env=s.prior.ENV, commands=gate.commands())
        m = dict(schema="give.membership.slot32.v1", inputs=inputs, freeze=s.digest(inputs),
                 checks=[record(item, True) for item in checks])
        cls.pin, cls.hold = s.digest(m), "1"*64
        files = {"reservation.json": dict(manifest=cls.pin, hold=cls.hold),
                 "complete.json": dict(blocks=8, rows=64, manifest=cls.pin)}
        for i, block in enumerate(blocks):
            for tag in ("before", "after"):
                files[f"{i}-{tag}.json"] = dict(utc="2026-01-01T00:00:00+00:00", load=[1, 2, 3])
            for j, item in enumerate(block):
                files[f"{i}-{j}.json"] = record(item, False)
        cls.raw = dict(manifest=m, capture=files)

    def test_actual_admission(self):
        path = gate.HERE/"manifest.json"
        pin = "d6d58f10b03ad5e2a09165bab7c2d30b1ed9ebd918247b05d830323a1547f43b"
        self.assertEqual(s.sha(path), pin)
        data = s.read(path)
        gate.validate(data, pin)
        self.assertEqual(data["freeze"], "2812b5d7d9e86fb795b85e1bd6f12503cb4e334171e6f66d89cfbf8aa92b091b")
        parent = s.read(s.HERE/"manifest.json")["inputs"]
        self.assertEqual(s.sha(s.HERE/"manifest.json"), gate.PARENT)
        inputs = data["inputs"]
        for k, v in inputs["files"].items():
            if not k.startswith("civil/new/"):
                self.assertEqual(parent["files"][k.replace("/old/", "/new/")], v)
        self.assertEqual(inputs["files"]["civil/new/aot/Measure"], gate.EXE)
        self.assertEqual(inputs["files"]["civil/new/"+s.IL+"GiveNumeric.dll"], gate.KERNEL)
        for case, item in inputs["work"].items():
            rows = s.probes("civil") if case == "boundary" else s.labels("civil", case)
            self.assertEqual(item["labels"], s.sha256(s.csv(rows)).hexdigest())
            self.assertEqual(item["answers"], s.sha256(s.csv([row[-2:] for row in rows])).hexdigest())

    def test_order(self):
        checks, blocks = gate.schedule()
        self.assertEqual(len(set(checks)), 12)
        self.assertEqual(len(blocks), 8)
        for i in range(0, 8, 2):
            self.assertEqual(blocks[i][::-1], blocks[i+1])
            self.assertEqual(len(set(blocks[i])), 8)
        self.assertEqual(s.digest(gate.commands()["blocks"]), gate.ORDER)

    def test_report(self):
        result = report32.summarize(self.raw, self.pin, self.hold)
        self.assertTrue(result["numericalGate"])
        self.assertEqual(result["absoluteByBlock"]["mixed"]["baseline"]["maxMin"], 1)
        records = result["processes"]
        for row in records:
            if row["role"] == "candidate":
                row["median"] *= 1.25
        adverse = report32.comparisons(records)
        self.assertFalse(adverse["protected"])
        self.assertTrue(adverse["comparisons"]["candidate/baseline"]["mixed"]["recurring"])

    def test_order_reversal(self):
        rows = report32.summarize(self.raw, self.pin, self.hold)["processes"]
        for row in rows:
            if row["role"] == "candidate":
                ref = next(r for r in rows if r["case"] == row["case"] and r["role"] == "baseline"
                           and r["block"] == row["block"])
                row["median"] = ref["median"] * (1.01 if row["position"] < ref["position"] else .83)
        result = report32.comparisons(rows)
        self.assertTrue(result["material"] and result["orderReversal"])
        self.assertFalse(result["protected"])

    def test_reject_drift(self):
        for edits in (dict(process_ns=1), dict(argv=[]), dict(stderr="error"), dict(case="boundary")):
            raw = deepcopy(self.raw)
            raw["capture"]["0-0.json"].update(edits)
            with self.assertRaises(ValueError):
                report32.summarize(raw, self.pin, self.hold)
        raw = deepcopy(self.raw)
        r = raw["capture"]["0-0.json"]
        r["stdout"] = r["stdout"].replace("5500721694729216", "0")
        with self.assertRaises(ValueError):
            report32.summarize(raw, self.pin, self.hold)
        with patch.dict(gate.os.environ, {}, clear=True), self.assertRaises(ValueError):
            gate.reservation(gate.HERE, self.pin)


if __name__ == "__main__":
    unittest.main()
