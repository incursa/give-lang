"""Run with python3 -B Benchmarks/Discovery/test_discovery.py."""
import copy
import json
import unittest

from run import records
from validate import REGISTER, unique, validate


class DiscoveryTests(unittest.TestCase):
    def test_invalid_register(self):
        clean = json.loads(REGISTER.read_text(encoding="utf-8"), object_pairs_hook=unique)
        validate(clean)
        for key, replacement in [
                ("id", "jq-filter"), ("rank", True), ("category", "etl"),
                ("status", "proposal"), ("license_url", "file:///tmp/license"),
                ("license", " "), ("references", []), ("A", ""), ("B", "")]:
            with self.subTest(key=key), self.assertRaises(ValueError):
                doc = copy.deepcopy(clean)
                doc["candidates"][0][key] = replacement
                validate(doc)
        for score in (True, 3, 5):
            with self.subTest(source=score), self.assertRaises(ValueError):
                doc = copy.deepcopy(clean)
                doc["candidates"][0]["score"]["source"] = score
                validate(doc)
        with self.assertRaises(ValueError):
            validate(dict(clean, dataset_policy="upstream"))
        with self.assertRaises(ValueError):
            json.loads('{"rank":1,"rank":2}', object_pairs_hook=unique)

    def test_sparse_metadata(self):
        text = "frame:5  pts:5   pts_time:0.2\nlavfi.blackframe.pblack=99\n"
        self.assertEqual(records("ffmpeg", text), [(5, 99)])
        self.assertEqual(records("ffmpeg", ""), [])
        for malformed in (text.splitlines()[0], text.replace("pts:5", "pts:4"),
                          text.replace("pblack", "wrong"), text + "junk"):
            with self.subTest(output=malformed), self.assertRaises(ValueError):
                records("ffmpeg", malformed)


if __name__ == "__main__":
    unittest.main()
