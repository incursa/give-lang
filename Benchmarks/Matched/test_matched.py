"""Fixture, pairing and evidence rejection tests. No timing process is started."""
import copy
import gzip
import json
import unittest

import campaign as c
import fixtures as f
import report as r


class Domains(unittest.TestCase):
    def test_mixed_faults(self):
        for family in f.FAMILIES:
            valid, mixed = (f.labels(family,k) for k in f.CASES)
            self.assertEqual(len(valid),2048)
            self.assertEqual(len(mixed),2048)
            self.assertEqual(sum(x[-2]!=0 for x in mixed),128)
            for i, (a,b) in enumerate(zip(valid,mixed)):
                self.assertEqual(a[-2],0)
                if i%16==15:
                    self.assertNotEqual(b[-2],0)
                    self.assertEqual(b[-1],0)
                else:
                    self.assertEqual(a,b)

    def test_demand_and_bounds(self):
        self.assertEqual(f.oracle("capacity",0,0,0,f.MAX),(0,f.MAX))
        self.assertEqual(f.oracle("capacity",1,0,0,f.MAX),(2,0))
        self.assertEqual(f.oracle("capacity",1,0,1,f.MAX),(1,0))
        self.assertEqual(f.oracle("capacity",f.MAX,-1,0,f.MAX),(4,0))
        self.assertEqual(f.oracle("alpha",255,0,255,0),(0,0))
        self.assertEqual(f.oracle("alpha",1,30,0,34),(0,1))
        self.assertEqual(f.oracle("route",f.IP,0,0,7),(0,7))
        self.assertEqual(f.oracle("route",f.IP,0,32,7),(0,-1))
        self.assertEqual(f.oracle("route",0,0,f.MAX,0),(4,0))
        self.assertEqual(f.oracle("orient",f.MAX,f.MAX,f.MAX,f.MAX),(4,0))
        self.assertEqual(f.oracle("orient",f.LO,f.LO,f.HI,f.LO),(0,2**63-2**31))
        self.assertEqual(f.oracle("civil",1,1,1,0),(0,0))
        self.assertEqual(f.oracle("civil",1900,2,29,0),(4,0))
        self.assertEqual(f.oracle("civil",2000,2,29,0),(0,1051456320))

    def test_order(self):
        for family in f.FAMILIES:
            first,second = (c.order(family,rep) for rep in ("A","B"))
            self.assertEqual(first,second[::-1])
            self.assertEqual(len(set(first)),27)

    def test_votes(self):
        # A and B can disagree even if the final vote is within the target.
        rows = []
        for case in f.CASES:
            rows.append(dict(case=case,variable=False,runs=dict(A=dict(ratio=.9),B=dict(ratio=1.3)),ratio=1.1))
        vote = r.family_vote(rows,1.10)
        self.assertTrue(vote["disagreement"])
        self.assertTrue(vote["passed"])
        with self.assertRaises(ValueError):
            r.family_vote(rows[:1],1.10)
        for invalid in ([0]*9,[1]*8,[float("nan")]*9):
            with self.assertRaises(ValueError):
                r.stats(invalid)


class Archived(unittest.TestCase):
    def test_independent_replay(self):
        summary = r.archive_summary()
        self.assertTrue(summary["complete"])
        self.assertEqual(summary["failures"], [])
        self.assertFalse(summary["claim"])
        self.assertEqual(len(summary["rows"]),40)
        self.assertEqual(len(summary["process"]),45)
        self.assertEqual(len(summary["controls"]),10)
        self.assertEqual(summary["evidence_sha256"],r.EVIDENCE_SHA256)
        for row in summary["rows"]:
            self.assertEqual(len(row["runs"]),2)
            self.assertEqual(len(row["runs"]["A"]["give_ns"]),9)
            self.assertEqual(row["work"]["failures"],128 if row["case"]=="mixed" else 0)
            if row["target"]=="wasm":
                self.assertEqual(row["wasm_per_sample"]["directional_crossings"],2*128*2048)

    def test_invalid_order_or_totals(self):
        raw = json.loads(gzip.decompress(r.ARCHIVED_BUNDLE.read_bytes()))
        for field in ("case", "arm", "process_ns", "stdout"):
            doc = copy.deepcopy(raw)
            row = next(x for x in doc["captures"]["capacity/A"]["launches"] if x["case"]=="mixed")
            if field=="stdout":
                lines = row[field].splitlines()
                parts = lines[-1].split(",")
                parts[-2] = "0"
                lines[-1] = ",".join(parts)
                row[field]="\n".join(lines)
            else:
                row[field] = 1 if field=="process_ns" else "bad"
            with self.assertRaises(ValueError):
                r.summarize(doc)

    def test_timing_failure_excludes_family(self):
        doc = json.loads(gzip.decompress(r.ARCHIVED_BUNDLE.read_bytes()))
        record = doc["captures"]["capacity/A"]
        row = record["launches"][0]
        row["code"]=1
        record["failures"]=[dict(case=row["case"],arm=row["arm"],reason="failure control")]
        summary = r.summarize(doc)
        self.assertEqual(len(summary["failures"]),1)
        self.assertTrue(all(s["validated"]==4 for s in summary["coverage"].values()))
        self.assertFalse(any(row["family"]=="capacity" for row in summary["rows"]))


@unittest.skipUnless(r.PINS.exists(), "requires preflight")
class Evidence(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.pins = c.read(r.PINS)
        cls.bundle = r.collect(partial=True)

    def test_replay(self):
        summary = r.summarize(self.bundle,partial=True)
        self.assertFalse(summary["failures"])
        self.assertFalse(summary["claim"])
        self.assertEqual(len(summary["families"]),20)
        if summary["complete"]:
            self.assertEqual(len(summary["rows"]),40)
            self.assertEqual(len(summary["process"]),45)
            self.assertEqual(len(summary["controls"]),10)

    def test_reject_changed_check(self):
        for field, bad in (("stderr","failure"),("code",1),("arm","wasm"),("argv",[]),("stdout","")):
            doc = copy.deepcopy(self.bundle)
            doc["captures"]["capacity/check"]["launches"][0][field] = bad
            with self.assertRaises(ValueError):
                r.summarize(doc,partial=True)

    def test_reject_broken_campaign(self):
        for key in ("capacity/check","civil/check"):
            broken = copy.deepcopy(self.bundle)
            broken["captures"][key]["launches"].pop()
            with self.assertRaises(ValueError):
                r.summarize(broken,partial=True)

    def test_work_and_time(self):
        if "capacity/A" not in self.bundle["captures"]:
            self.skipTest("pending measurements")
        raw = self.bundle["captures"]["capacity/A"]["launches"]
        row = next(x for x in raw if x["case"]=="mixed" and x["arm"]=="jit")
        for i in (0,1,2,3,4,5,6):
            rows = row["stdout"].splitlines()
            fields = rows[-1].split(",")
            fields[i] = "-2"
            rows[-1] = ",".join(fields)
            with self.assertRaises(ValueError):
                r.verified_launch(row | dict(stdout="\n".join(rows)),"capacity","mixed","jit",self.pins,False)
        with self.assertRaises(ValueError):
            r.verified_launch(row | dict(process_ns=1),"capacity","mixed","jit",self.pins,False)


if __name__=="__main__":
    unittest.main()
