"""Run offline without a compiler, lab cache, browser or benchmark executables."""
import copy
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import hashlib
import unittest

from compare import compare, compare_suites
from build import extra
from build import DEFAULT_BASELINE, HERE, history, measured, render


class Scorecard(unittest.TestCase):
    def setUp(self):
        self.doc = json.loads((HERE/"421ddd1.json").read_bytes(), object_pairs_hook=history.unique)
        self.base = history.read(DEFAULT_BASELINE)

    def test_clocks(self):
        table = list(measured(self.doc))
        self.assertEqual(len(table), 27)
        self.assertEqual(len({(r["family"], r["case"], r["clock"], r["workers"]) for r in table}), 27)
        search, process = [r for r in table if r["case"] == "N = 12" and r["workers"] == 2]
        self.assertLess(search["jit"]["ms"], search["aot"]["ms"])
        self.assertGreater(process["jit"]["ms"], process["aot"]["ms"])
        self.assertEqual([round(r["ref"]["ms"], 2) for r in table if r["family"] == "jq"], [259.46, 3.43])

    def test_reject(self):
        for mutate in [
                lambda doc: doc["rows"].pop(),
                lambda doc: doc["rows"].append(doc["rows"][0]),
                lambda doc: doc["rows"][0]["roi_ms"].update(median=0),
                lambda doc: doc["rows"][-1]["process_ms"].update(variable=None),
                lambda doc: doc["rows"][-1]["work"].update(sum=0),
                lambda doc: doc["rows"][-2].update(input_sha256="0"*64),
                lambda doc: doc.update(archive_sha256="changed")]:
            changed = copy.deepcopy(self.doc)
            mutate(changed)
            with self.assertRaises(ValueError):
                list(measured(changed))
        self.base["metrics"][0]["work"]["wrong"] = 1
        with self.assertRaises(ValueError):
            render(self.doc, self.base)

    def test_history(self):
        other = copy.deepcopy(self.doc)
        values = list(compare(self.doc, other))
        self.assertEqual(len(values), 85)
        self.assertTrue(all(v["change_percent"] == 0 for v in values))
        other["rows"][-1]["process_ms"].update(samples=[20]*9, median=20, min=20, max=20,
                                                cv=0, variable=False)
        changes = [v for v in compare(self.doc, other) if v["change_percent"]]
        self.assertEqual(len(changes), 1)
        self.assertGreater(changes[0]["change_percent"], 100)
        other["host"]["cpu"] = "Other"
        with self.assertRaises(ValueError):
            list(compare(self.doc, other))

    def test_expanded(self):
        doc = json.loads((HERE/"8e79f30.json").read_bytes(), object_pairs_hook=history.unique)
        self.assertEqual({p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in extra.DEFAULT}, {
            "controls.json": "70fcc6f93b2e06cf4a7c2c1b522b30da32eda9ba9eee639a91a29db3ead86829",
            "ripgrep.json": "cd23704fd1f23386f883f94b16c178bf332a3721f2f608d6c43739cb2c553c46",
            "rollup.json": "96537fc1a4b75f1f78a9f861815c8c7b5eb680a3a9001226eb1bba891fc4407c",
        })
        page = render(doc, self.base, extra.DEFAULT)
        rows = json.loads(page.split('type="application/json">')[1].split("</script>")[0])["rows"]
        self.assertEqual(sum(not r.get("archived") for r in rows), 38)
        added = [r for r in rows if r.get("added")]
        self.assertEqual(len(added), 11)
        self.assertEqual([r["work"]["give_bytes_read"] for r in added if r["family"] == "ripgrep"],
                         [4194304, 8388608, 8388608])
        delta = list(compare_suites(doc, doc, extra.DEFAULT, extra.DEFAULT))
        self.assertEqual(len(delta), 33)
        self.assertTrue(all(x["change_percent"] == 0 for x in delta))
        with self.assertRaises(ValueError):
            render(self.doc, self.base, extra.DEFAULT)
        with self.assertRaises(ValueError):
            render(doc, self.base, extra.DEFAULT * 2)
        with TemporaryDirectory() as tmp:
            f = Path(tmp) / "copy.json"
            old = HERE / "more/ripgrep.json"
            for mutate in [lambda r: r["jit"].pop(), lambda r: r["aot"].append(1),
                           lambda r: r["work"].update(matches=9), lambda r: r.update(clock="Search"),
                           lambda r: r.update(workers=2), lambda r: r.update(input_sha256="invalid")]:
                bad = json.loads(old.read_bytes())
                mutate(bad["rows"][0])
                f.write_text(json.dumps(bad))
                with self.assertRaises(ValueError):
                    list(compare_suites(doc, doc, [old], [f]))

    def test_offline(self):
        self.doc["runtime"] = "</script><unsafe>"
        page = render(self.doc, self.base)
        self.assertNotIn("<unsafe>", page)
        self.assertNotIn("__DATA__", page)
        self.assertNotIn("<script src", page)
        data = json.loads(page.split('type="application/json">')[1].split("</script>")[0])
        self.assertTrue(any(r["aot"] is None and r["archived"] for r in data["rows"]))


if __name__ == "__main__":
    unittest.main()
