"""Synthetic records only. Tests never invoke a deployment or reserve a slot."""
from copy import deepcopy
import unittest
from unittest.mock import patch

import review
import slot31 as s


def record(item, check):
    f, c, r = item
    native = r == "native"
    lines = ["native" if native else "10.0.16,False,1"]
    if not check:
        n = 90 if r == "candidate" and f == "civil" else 100
        w = s.work(f, c)
        sums = [1024*w["status_sum"], 1024*w["failures"], 1024*w["payload_sum"] % 2**64]
        for i in range(-3, 9):
            lines.append(",".join(map(str, [i, n, 10**9, -1 if native else 0, *sums])))
    return dict(family=f, case=c, role=r, argv=s.argv(*item, check), stdout="\n".join(lines)+"\n",
                stderr="", code=0, process_ns=2000)


class Replay(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        checks, blocks = s.schedule()
        m = dict(schema="give.small.slot31.v1", tools=s.tools(), inputs=dict(env=s.prior.ENV),
                 checks=[record(item, True) for item in checks], commands=s.commands())
        cls.pin = s.digest(m)
        cls.hold = "d"*64
        files = {"complete.json": dict(manifest=cls.pin, blocks=8, rows=128),
                 "reservation.json": dict(manifest=cls.pin, hold=cls.hold)}
        for i, block in enumerate(blocks):
            for tag in ("before", "after"):
                files[f"{i}-{tag}.json"] = dict(utc="2026-01-01T00:00:00+00:00", load=[0, 0, 0])
            for j, item in enumerate(block):
                files[f"{i}-{j}.json"] = record(item, False)
        cls.raw = dict(manifest=m, capture=files)

    def test_frozen_preflight(self):
        pin = "7bc526aeedad986c362df88cc1d2ee7e53fd2609e24d4564da2717d7ff29e129"
        path = s.HERE / "manifest.json"
        self.assertEqual(s.sha(path), pin)
        manifest = s.read(path)
        s.validate_manifest(manifest, pin)
        for f in s.DOMAINS:
            for case, data in manifest["inputs"]["work"][f].items():
                rows = s.probes(f) if case == "boundary" else s.labels(f, case)
                self.assertEqual(data["labels"], s.sha256(s.csv(rows)).hexdigest())
                self.assertEqual(data["answers"], s.sha256(s.csv([r[-2:] for r in rows])).hexdigest())
                if case != "boundary":
                    self.assertEqual(data["batch"], [1024*sum(r[-2] for r in rows),
                                                     1024*sum(r[-2] != 0 for r in rows),
                                                     1024*sum(r[-1] for r in rows) % 2**64])

    def test_design(self):
        checks, blocks = s.schedule()
        self.assertEqual(24, len(set(checks)))
        self.assertEqual(8, len(blocks))
        for i in range(0, 8, 2):
            self.assertEqual(16, len(set(blocks[i])))
            self.assertEqual(blocks[i][::-1], blocks[i+1])
        self.assertEqual(s.digest(s.commands()), "5c49ebd03b71a0e43020ac036c67b7f11534259e7120e91cf1ee351e6db1f3fe")

    def test_report(self):
        result = review.summarize(self.raw, self.pin, self.hold)
        self.assertTrue(result["numericalGate"])
        self.assertTrue(result["domains"]["civil"]["material"])
        self.assertFalse(result["domains"]["alpha"]["material"])
        processes = [p for p in result["processes"] if p["family"] == "alpha"]
        for row in processes:
            if row["role"] == "candidate":
                row["median"] *= 1.12
        adverse = review.comparisons(processes)
        self.assertFalse(adverse["protected"])
        self.assertEqual(adverse["lostReferencePasses"], ["cs-aot"])
        self.assertTrue(adverse["comparisons"]["candidate/baseline"]["valid"]["recurring"])

    def test_drift(self):
        for update in (dict(role="candidate"), dict(stderr="unexpected"), dict(process_ns=5),
                       dict(code=1), dict(argv=[]), dict(stdout="native\n")):
            raw = deepcopy(self.raw)
            raw["capture"]["0-0.json"].update(update)
            with self.assertRaises(ValueError):
                review.summarize(raw, self.pin, self.hold)
        raw = deepcopy(self.raw)
        row = raw["capture"]["0-0.json"]
        row["stdout"] = row["stdout"].replace(",267806720", ",267806721")
        with self.assertRaises(ValueError):
            review.summarize(raw, self.pin, self.hold)

    def test_approval_required(self):
        with patch.dict(s.os.environ, {}, clear=True), self.assertRaises(ValueError):
            s.reserve(s.HERE, self.pin)


if __name__ == "__main__":
    unittest.main()
