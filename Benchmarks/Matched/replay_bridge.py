"""Reconstruct the separate ABI diagnostic from its immutable offline bundle."""
import gzip
import hashlib
import json
from pathlib import Path
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE / "Bridge"))
import diagnose

ARCHIVE = "40d6a084189d886cf6d621f19b78f044e9cf6e75873a5dd1cdca9a7e3f48f62c"
CANONICAL = "0ed6697e2a8e1247bed8e2490edcbb8f9d67eb2eb89928c3a008d28e7e374c44"


def replay():
    bundle = (HERE / "evidence" / "bridge.json.gz").read_bytes()
    if hashlib.sha256(bundle).hexdigest() != ARCHIVE:
        raise ValueError("unexpected bridge archive")
    result = diagnose.summarize(json.loads(gzip.decompress(bundle)))
    if result["hash"] != CANONICAL:
        raise ValueError("unexpected bridge content")
    return result


if __name__ == "__main__":
    print(json.dumps(replay(), indent=2))
