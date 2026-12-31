"""Offline checks. Historical operands and observations are test vectors only."""
from copy import deepcopy
from datetime import datetime, timezone
import json
import os
import unittest
from unittest.mock import patch

import replay33 as r
import stage33 as s
import slot33
from plan33 import HERE, old, sha, encode


class Stages(unittest.TestCase):
    def test_managed_pins(self):
        record = s.managed()
        observed = record.pop("observedFiles")
        self.assertEqual(encode(record), encode(s.p.proposal()))
        self.assertEqual(observed[s.BASE]["runtime"], s.a.RUNTIME["async03"])
        self.assertNotEqual(observed[s.BASE]["runtime"], observed[s.NEW]["runtime"])
        for side in s.SIDES:
            self.assertEqual(observed[side]["assembly"], record["service"])
            self.assertEqual(observed[side]["inspection"], record["inspection"])

    def test_no_implicit_grants(self):
        with patch.dict(os.environ, {"GIVE_LAB_HOLD": os.environ["GIVE_LAB_HOLD"]}, clear=True):
            with self.assertRaisesRegex(ValueError, "grant"):
                slot33.reservation(s.LAB, "0"*64)
            with self.assertRaisesRegex(ValueError, "build grant"):
                s.publish()
            with self.assertRaisesRegex(ValueError, "cold grant"):
                s.cold("0"*64)

    def test_cold_records(self):
        prior = old.slot.cold30.replay()
        checks, outputs = {}, {}
        for group, rows in prior["checks"].items():
            side, rt = group.split("/")
            checks[s.p.SIDES[side]+"/"+rt] = rows
            for row in rows:
                text = row.pop("output")
                key = row["stdout"] = sha(text.encode())
                outputs[key] = text
        s.check_rows(checks, outputs)
        trace = checks[s.NEW+"/aot"][1]["stdout"]
        outputs[trace] += "drift"
        with self.assertRaisesRegex(ValueError, "stdout"):
            s.check_rows(checks, outputs)

    def test_offline_replay_of_prior_observations(self):
        data = old.read()
        historical = old.summarize(data)["cells"]
        files = data["capture"]
        files["reservation.json"]["receipt"] = old.RECEIPT
        # Relabel only the revision coordinate in memory. Compare every metric
        # to the original calculation, then reject a changed arm.
        for i, key in enumerate(s.managed()["schedule"]):
            row = files[f"row-{i:04}.json"]
            row["key"][3] = s.p.SIDES[row["key"][3]]
            self.assertEqual(row["key"], key)
        start = datetime.fromisoformat(json.loads(data["receipt"])["utc"])
        obs, _ = r.observations(files, start, old.PIN, old.HOLD, old.RECEIPT)
        expected = encode(historical).replace(b"base36/", b"base38b/").replace(b"async03/", b"balance39c/")
        self.assertEqual(json.loads(expected), r.compare(obs))
        files["row-0000.json"]["key"][-1] = "give"
        with self.assertRaises(ValueError):
            r.observations(files, start, old.PIN, old.HOLD, old.RECEIPT)

    def test_formal_link_identity(self):
        data = old.read()
        receipt = json.loads(data["receipt"])
        manifest = deepcopy(data["manifest"])
        link = manifest["files"]["linker"]
        manifest["deployment"] = dict(files=dict(
            links={v: dict(runtime=link[k]["Monad.Runtime.dll"], caller=link[k]["caller"],
                           service=link[k]["MatchedFlows.dll"]) for k, v in s.p.SIDES.items()},
            deployments={v: manifest["files"]["deployment"][k] for k, v in s.p.SIDES.items()}))
        receipt.update(order=s.p.ORDER, manifest=sha(encode(manifest)),
                       pair={v: receipt["pair"][k] for k, v in s.p.SIDES.items()})
        raw = encode(receipt)
        self.assertEqual(slot33.formal(manifest, raw, sha(raw)).tzinfo, timezone.utc)
        receipt["pair"][s.BASE]["native"] = "0"*64
        raw = encode(receipt)
        with self.assertRaisesRegex(ValueError, "formal deployment"):
            slot33.formal(manifest, raw, sha(raw))


if __name__ == "__main__":
    s.guard()
    unittest.main()
