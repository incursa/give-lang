"""Verify the original local Slot 32 capture without running a workload."""
import gzip
import json
from pathlib import Path
from statistics import median

from report32 import gate, need, summarize


ARCHIVE = "ce27e2388a1c6fb7a5ac4b932f254ab967e6dc3f87dacc5e6b9fb85c9e8a0928"
MANIFEST = "d6d58f10b03ad5e2a09165bab7c2d30b1ed9ebd918247b05d830323a1547f43b"
RESERVATION = "c5efa58a62fb84ce927afa2c4608ab4ced215a24275aebe5a9728258ede19307"


def replay():
    folder = Path(__file__).resolve().parent
    archive = folder / "slot32.json.gz"
    need(gate.sha(archive) == ARCHIVE, "archive digest")
    need(gate.sha(folder / "manifest.json") == MANIFEST, "manifest digest")
    raw = json.loads(gzip.decompress(archive.read_bytes()))
    need(raw["manifest"] == gate.read(folder / "manifest.json"), "different manifest")
    report = summarize(raw, MANIFEST, RESERVATION)
    # A separate check on the one high-variance process. The original
    # decision uses every measurement and the original process medians.
    flags = report["flagged"]
    need(len(flags) == 1 and (flags[0]["case"], flags[0]["role"], flags[0]["block"]) ==
         ("valid", "native", 4), "unexpected process flag")
    ratio = report["comparisons"]["candidate/native"]
    block = flags[0]["block"]
    candidate = report["absoluteByBlock"]["valid"]["candidate"]["ns"][block]
    valid = median((candidate / flags[0]["min"], ratio["valid"]["blocks"][block + 1]))
    sensitivity = median((valid, ratio["mixed"]["repeats"][block // 2]))
    need(sensitivity < ratio["family"]["limit"], "flag changes family pass")
    report["singleFlagSensitivity"] = dict(block=block, familyRatio=sensitivity)
    return report


if __name__ == "__main__":
    print(json.dumps(replay(), indent=2, sort_keys=True, allow_nan=False))
