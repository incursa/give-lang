"""Synthetic evidence only. No deployment, reservation or clocks."""
import copy
import gzip
import os
from pathlib import Path
import unittest
from unittest.mock import patch

import portfolio as p
import review34 as review
import slot34 as slot


def fixture():
    inputs = slot.frozen_inputs()
    receipt = dict(schema="give.portfolio.clearance.v1", inputs=p.digest(inputs), pins=p.PINS,
                   plan=p.PLAN, gates={g: True for g in p.GATES}, evidence="1"*64)

    def row(f, c, r, cold):
        text = "native\n" if r == "native" else "10.0.16,False,1\n"
        data = dict(family=f, case=c, role=r, argv=p.argv(f, c, r, cold), code=0, stderr="")
        if not cold:
            ticks = 900 if r == "candidate" and f in p.CHANGED else 1000
            alloc = -1 if r == "native" else 0
            for trial in range(-3, 9):
                line = [trial, ticks, 10**9, alloc, *inputs["work"][f][c]]
                text += ",".join(map(str, line))+"\n"
            data["process_ns"] = 12*ticks+1
        return dict(data, stdout=text)

    checks, blocks = p.schedule()
    m = dict(inputs=inputs, receipt=receipt, checks=[row(*x, True) for x in checks])
    pin, hold = p.digest(m), "2"*64
    cap = {"reservation.json": dict(manifest=pin, hold=hold),
           "complete.json": dict(manifest=pin, blocks=8, rows=320)}
    for i, block in enumerate(blocks):
        for j, phase in enumerate(("before", "after")):
            cap[f"{i}-{phase}.json"] = dict(utc=f"2000-01-01T00:00:{2*i+j:02}+00:00", load=[1, 1, 1])
        for j, item in enumerate(block):
            cap[f"{i}-{j}.json"] = row(*item, False)
    return dict(manifest=m, capture=cap), (pin, hold, p.digest(receipt))


class Portfolio(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.raw, cls.pins = fixture()

    def test_balance(self):
        checks, blocks = p.schedule()
        self.assertEqual(len(checks), 60)
        self.assertEqual(len(slot.paths(self.raw["manifest"]["inputs"]["pins"]["arms"])), 32)
        for i in range(0, 8, 2):
            self.assertEqual(blocks[i][::-1], blocks[i+1])
        for f in p.FAMILIES:
            for c in p.CASES:
                orders = [[r for g, k, r in b if (f, c) == (g, k)] for b in blocks]
                for r in p.ROLES:
                    self.assertEqual(sorted(o.index(r) for o in orders), [0, 0, 1, 1, 2, 2, 3, 3])
                self.assertTrue(all(abs(o.index("candidate")-o.index("baseline")) == 1 for o in orders))

    def test_portable(self):
        encoded = p.encode(self.raw)
        self.assertNotIn(b"/private/", encoded)
        self.assertNotIn(b"/Users/", encoded)
        blob = gzip.compress(encoded, mtime=0)
        original = Path.read_bytes
        with patch.object(Path, "read_bytes", autospec=True,
                          side_effect=lambda path: blob if path.name == "synthetic.gz" else
                          original(path)), patch("subprocess.run", side_effect=AssertionError):
            result = review.replay(Path("synthetic.gz"), p.sha256(blob).hexdigest(), *self.pins)
            with self.assertRaises(ValueError):
                review.replay(Path("synthetic.gz"), "0"*64, *self.pins)
        self.assertEqual(len(result["processes"]), 320)
        self.assertTrue(result["numericalGate"])
        self.assertTrue(all(v["count"] == 5 for v in result["votes"].values()))

    def test_guard_and_terminal(self):
        with patch.dict(os.environ, {}, clear=True):
            with self.assertRaises(ValueError):
                slot.reserve(Path("."), self.pins[0])
        raw = copy.deepcopy(self.raw)
        del raw["capture"]["complete.json"]
        with self.assertRaises(ValueError):
            review.summarize(raw, *self.pins)
        with self.assertRaises(ValueError):
            p.validate_manifest(raw["manifest"], self.pins[0], "0"*64)
        receipt = raw["manifest"]["receipt"]
        receipt["gates"]["abiAndFaultOrder"] = False
        with self.assertRaises(ValueError):
            p.authorize(raw["manifest"]["inputs"], receipt, p.digest(receipt))

    def test_no_cold_grant(self):
        with patch.dict(os.environ, {"GIVE_PORTFOLIO_COLD": ""}), patch.object(slot, "verify") as verify:
            with self.assertRaisesRegex(ValueError, "cold grant"):
                slot.admit(Path("."), self.pins[0], Path("absent"), self.pins[2])
            verify.assert_not_called()

    def test_controls(self):
        cap = self.raw["capture"]
        key = next(k for k, x in cap.items() if x.get("family") == "capacity" and x["case"] == "mixed")
        row = cap[key]
        self.assertIn(",371712,131072,", row["stdout"])
        item = ("capacity", "mixed", row["role"])
        for changed in (dict(process_ns=1), dict(code=1), dict(stderr="failure"), dict(argv=[]),
                        dict(stdout=row["stdout"].replace(",371712,", ",524288,")),
                        dict(stdout=row["stdout"].replace(",131072,", ",0,"))):
            with self.assertRaises(ValueError):
                p.validate(row | changed, item, False)
        check = self.raw["manifest"]["checks"][0]
        with self.assertRaises(ValueError):
            p.validate(check | {"stdout": check["stdout"]+"0\n"}, p.schedule()[0][0], True)

    def test_episodes(self):
        def decide(edit):
            samples = [dict(block=i, case=c, family=f, role=r, median=edit(i, f, r))
                       for i, b in enumerate(p.schedule()[1]) for f, c, r in b]
            return review.decide(samples)

        def moved(i, f, r):
            return .90 if r == "candidate" and f in p.CHANGED else 1.

        noise = decide(lambda i, f, r: 1.06 if (f, r) == ("route", "candidate") else moved(i, f, r))
        self.assertFalse(noise["numericalGate"])
        self.assertIn("route", noise["identicalImageWarnings"])
        adverse = decide(lambda i, f, r: 1.06 if (f, r) == ("orient", "candidate") else moved(i, f, r))
        self.assertFalse(adverse["numericalGate"])
        self.assertFalse(adverse["identicalImageWarnings"])
        jitter = decide(lambda i, f, r: 1.01 if i < 2 and (f, r) == ("alpha", "candidate")
                        else moved(i, f, r))
        self.assertIn("family", jitter["domains"]["alpha"]["drift"])
        self.assertFalse(jitter["numericalGate"])
        flip = decide(lambda i, f, r: (.79 if r == "native" else .98 if r == "candidate" else 1.)
                      if f == "route" else moved(i, f, r))
        self.assertEqual(flip["identicalImageWarnings"]["route"]["flips"], ["native"])
        loss = decide(lambda i, f, r: .79 if r == "native" and i < 2 else 1)
        self.assertEqual(loss["votes"]["candidate/native"]["count"], 0)
        self.assertEqual(loss["votes"]["candidate/cs-aot"]["count"], 5)
        twice = decide(lambda i, f, r: .49 if r == "native" and i < 4 else 1)
        self.assertTrue(twice["domains"]["orient"]["comparisons"]["candidate/native"]["valid"]["investigate"])


if __name__ == "__main__":
    unittest.main()
