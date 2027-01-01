"""Protocol controls run without starting any benchmark processes."""
from collections import Counter
from copy import deepcopy
import gzip
import json
from statistics import median
import unittest

import paired as p
import view
import confirm
import guarded


class Protocol(unittest.TestCase):
    def test_balance(self):
        for forward, reverse in ((0,1),(2,3)):
            order = p.order(forward)
            self.assertEqual(order, list(reversed(p.order(reverse))))
            self.assertEqual(len(order), 100)
            self.assertEqual(len(set(order)), 100)
            self.assertEqual(Counter(row[3] for row in order),
                             Counter(old=30,new=30,**{"cs-aot":10, "cs-jit":10, "native":10, "c-wasm":10}))
            for i,(f,case,arm,role) in enumerate(order):
                if role=="new":
                    self.assertEqual(abs(order.index((f,case,arm,"old"))-i),1)

    def test_paths(self):
        for k in p.REFS:
            def paths(role):
                return p.invocation("route","challenge",k,role,True)
            self.assertEqual(paths("old")[-3:],paths("new")[-3:])
            self.assertTrue(paths("new")[-3].endswith("route/challenge.csv"))
            self.assertIn("@candidate"," ".join(paths("new")))
            self.assertNotIn("@candidate"," ".join(paths("old")))

    def test_bands(self):
        self.assertEqual(view.band((.899, .8)), "gain")
        self.assertEqual(view.band((.9, 1.1)), "near")
        self.assertEqual(view.band((1.11, 1.2)), "loss")
        self.assertEqual(view.band((.91, .83)), "split")
        self.assertEqual(view.band((1.25, .81)), "split")
        self.assertEqual(view.pct(.99999), "0.0%")

    def test_calibration(self):
        for name in ("control", "proof"):
            data, summary = view.read(p.HERE/(name+".json.gz"))
            d = data["pins"]["domains"]
            self.assertEqual(view.same_code(d), name == "control")
            self.assertEqual(len(summary["results"]), 20)
            self.assertEqual(summary["evidence"], view.ARCHIVES[name+".json.gz"])
            for script, sha in data["pins"]["scripts"].items():
                self.assertEqual(sha, p.sha(p.HERE/script))

    def test_guarded_labels(self):
        expected = json.loads((p.HERE/"guarded.json").read_bytes())
        self.assertEqual(set(expected), set(guarded.cases()))
        for key, (_, oracle) in guarded.cases().items():
            rows = guarded.labels(oracle)
            self.assertEqual(p.sha256(guarded.csv(rows)).hexdigest(), expected[key]["input"])
            self.assertEqual(Counter(str(r[4]) for r in rows), expected[key]["counts"])

    def test_confirmation(self):
        path = p.HERE/"confirmation.json.gz"
        self.assertEqual(p.sha(path), "2e860d765d10343b081dbb7faa1d5e70406ba996fc32340e470fece0b32493f3")
        raw = json.loads(gzip.decompress(path.read_bytes()))
        self.assertEqual(raw["study"], view.ARCHIVES["proof.json.gz"])
        study = json.loads(gzip.decompress((p.HERE/"proof.json.gz").read_bytes()))
        checked = confirm.summarize(study,raw["pairs"])
        self.assertEqual(set(checked),set(p.CASES))
        self.assertTrue(all(len(line["ratios"]) == 16 for line in checked.values()))
        raw["pairs"][0].reverse()
        with self.assertRaises(ValueError):
            confirm.summarize(study,raw["pairs"])

    def test_reader(self):
        blob = json.loads(gzip.decompress(p.original.ARCHIVED_BUNDLE.read_bytes()))
        pins = blob["pins"]
        row = next(r for r in blob["captures"]["route/A"]["launches"] if
                   r["case"] == "mixed" and r["arm"] == "jit")
        arm = dict(row, family="route",pair="jit",label="old")
        self.assertEqual(len(p.lines(arm,pins)),9)
        bad = arm["stdout"].splitlines()
        bad[-1] = bad[-1].rsplit(",",1)[0]+",123"
        for change in (dict(label="new"),dict(arm="aot"),dict(case="valid"),dict(code=1),
                       dict(process_ns=0),dict(stderr="failure"),dict(stdout="\n".join(bad))):
            with self.subTest(change=list(change)),self.assertRaises(ValueError):
                p.lines(arm|change,pins)


class Evidence(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        path = p.HERE/"evidence.json.gz"
        cls.data = json.loads(gzip.decompress(path.read_bytes()))

    def test_full(self):
        summary = p.summarize(self.data)
        self.assertEqual(summary["evidence"], view.ARCHIVES["evidence.json.gz"])
        self.assertEqual(len(summary["results"]),20)
        # Independent check using raw timer ticks. Work per batch cancels in
        # each ratio. Reconstruct all repeat decisions from process medians.
        ticks = {}
        for index, block in enumerate(self.data["blocks"]):
            for row in block:
                key = (row["family"], row["case"], row["pair"], row["label"], index)
                ticks[key] = median(int(line.split(",")[1]) for line in row["stdout"].splitlines()[-9:])
        for r in summary["results"]:
            self.assertEqual(len(r["cases"]),2)
            self.assertEqual(len(r["change"]),2)
            arm,ref,_ = p.original.TARGETS[r["target"]]
            for key,numerator,denominator in (("change","new","old"),("new","new",ref),("old","old",ref)):
                for j in range(2):
                    def ratio(case, i):
                        def at(label):
                            return ticks[r["family"],case,arm,label,i]
                        return at(numerator)/at(denominator)
                    result = median(median(ratio(case, i) for i in [2*j,2*j+1]) for case in p.CASES)
                    self.assertAlmostEqual(result, r[key][j], places=12)

    def test_damage(self):
        cases = {
            "order":lambda d:d["blocks"][0].reverse(),
            "missing":lambda d:d["blocks"][2].pop(),
            "probe":lambda d:d["preflight"].pop(),
            "host":lambda d:d["pins"]["domains"]["alpha"]["new"].update({"aot-host":"different"}),
            "plan":lambda d:d["pins"]["domains"]["civil"]["new"].update({"plan.json":"different"}),
            "deployment":lambda d:d["pins"]["domains"]["route"]["new"].update({"aot-input":"different"}),
            "threshold":lambda d:d["pins"].update(protocol="other"),
        }
        for label, change in cases.items():
            with self.subTest(label=label),self.assertRaises(ValueError):
                altered=deepcopy(self.data)
                change(altered)
                p.summarize(altered)


if __name__ == "__main__":
    unittest.main()
