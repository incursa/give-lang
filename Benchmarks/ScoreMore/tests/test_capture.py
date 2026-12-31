"""Protocol and rejection checks. Raw replay tests run after a capture."""
import copy
import json
from pathlib import Path
import statistics
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import capture
import lab
import cases


class Protocol(unittest.TestCase):
    def test_order(self):
        for seed in (351, 353, 355, 361, 392, 488):
            order = list(lab.order(seed))
            self.assertEqual(len(order), 30)
            for block in range(-1, 9):
                self.assertEqual(sorted(k for b, k in order if b == block), sorted(lab.ARMS))

    def test_discard(self):
        spec = dict(family="unit", case="unit", reference="test", note="synthetic validation",
                    input_sha256="0"*64, work={}, seed=351, commands={})
        raw = dict(spec=spec, files={}, controls=lab.ENV, launches=[
            dict(block=b, arm=a, ns=1_000_000 if b >= 0 else 15_000_000)
            for b, a in lab.order(spec["seed"])])
        result = lab.replay(raw, spec, lambda a, row: None)
        for k in lab.ARMS:
            self.assertEqual(result[k], [1] * 9)
        for change in (dict(ns=0), dict(ns=True), dict(block=False), dict(arm="bad")):
            edited = copy.deepcopy(raw)
            edited["launches"][0].update(change)
            with self.assertRaises(ValueError):
                lab.replay(edited, spec, lambda a, row: None)
        raw["launches"].pop()
        with self.assertRaises(ValueError):
            lab.replay(raw, spec, lambda a, row: None)

    def test_spread(self):
        self.assertFalse(capture.stats([3]*9)["variable"])
        self.assertTrue(capture.stats([3]*8+[6])["variable"])


@unittest.skipUnless(capture.CARD.exists(), "requires a complete local capture")
class Raw(unittest.TestCase):
    def test_all_rows(self):
        card = json.loads(capture.CARD.read_bytes())
        self.assertEqual(len(card["rows"]), 6)
        for row, (spec, validate) in zip(card["rows"], capture.matrix(False), strict=True):
            raw = json.loads((lab.WORK / (spec["case"] + ".json")).read_bytes())
            self.assertEqual(row, lab.replay(raw, spec, validate))
            for key in lab.ARMS:
                self.assertGreater(statistics.median(row[key]), 0)
                self.assertEqual(len(row[key]), 9)

    def test_tree_failures(self):
        for tree in ("T1", "T3"):
            spec, validate = lab.tree(tree)
            raw = json.loads((lab.WORK / (tree + ".json")).read_bytes())
            for arm in lab.ARMS:
                row = next(r for r in raw["launches"] if r["arm"] == arm)
                text = row["stdout"].replace(str(spec["work"]["nodes"]), "0")
                with self.assertRaises(ValueError):
                    validate(arm, row | dict(stdout=text))
            with self.assertRaises(ValueError):
                lab.replay(raw | dict(files={}), spec, validate)
            with self.assertRaises(ValueError):
                lab.replay(raw, spec | dict(input_sha256="bad"), validate)

    def test_duplicate_work(self):
        _, validate = cases.discovery("small")
        raw = json.loads((lab.WORK / "small.json").read_bytes())
        for arm in lab.ARMS:
            row = next(r for r in raw["launches"] if r["arm"] == arm)
            doc = json.loads(row["stdout"])
            if arm == "ref":
                doc["groups"][0]["file_hash"] = "00" * 32
            else:
                doc["logical_hash_bytes"] += 1
            with self.assertRaises(ValueError):
                validate(arm, row | dict(stdout=json.dumps(doc)))

    def test_dense(self):
        _, validate = cases.dense()
        for arm in lab.ARMS:
            with self.assertRaises(ValueError):
                validate(arm, dict(stdout='{"rows":65536,"digest":0}', stderr=""))


if __name__ == "__main__":
    unittest.main()
